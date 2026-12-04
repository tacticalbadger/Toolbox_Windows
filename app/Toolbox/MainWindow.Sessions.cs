using System.Windows;
using Toolbox.Files;
using Toolbox.Model;
using Toolbox.Remote;
using Toolbox.Sidebar;
using Toolbox.Terminal;
using Toolbox.Workspaces;

namespace Toolbox;

/// <summary>Opening sessions, and everything the sidebar asks the window to do.</summary>
internal partial class MainWindow
{
    // ----- Connections -----

    public void OpenConnection(Connection connection) => Open(connection);

    public void BrowseFiles(Connection connection) => OpenFiles(connection);

    // ----- Where sessions go -----

    /// <summary>
    /// Where a new session goes when nobody chose a pane for it: an empty
    /// pane of the workspace in front, otherwise a workspace tab of its own
    /// at the end of the row, so tabs stay in the order the sessions were
    /// opened. Putting sessions side by side is left to the user: Split
    /// Right or Down and open into the empty pane, drop a connection on a
    /// pane's edge, or move a pane to another workspace. (The owner asked for
    /// this on the Mac, 2026-11-24. Do not bring back automatic splits.)
    ///
    /// Always among the tabs of this window: a workspace that is a window of
    /// its own is its sessions, not where sessions collect. One opened while
    /// such a window is in front (its shortcuts work there) goes here, and
    /// this window comes forward to show it.
    /// </summary>
    private (Workspace Workspace, PaneView Pane) PlaceForNewSession()
    {
        ComeForward();
        if (current.Panes.EmptyPane is { } empty) return (current, empty);
        var workspace = AddWorkspace();
        Select(workspace);
        return (workspace, workspace.Panes.FocusedPane);
    }

    /// <summary>
    /// Opens a connection in <paramref name="target"/>, a pane of
    /// <paramref name="workspace"/>; without one, where new sessions go.
    /// </summary>
    internal void Open(Connection connection, Workspace? workspace = null, PaneView? target = null)
    {
        if (connection.Kind.IsFileTransfer())
        {
            OpenFiles(connection, workspace, target);
            return;
        }
        if (connection.Kind == ConnectionKind.Vnc)
        {
            Prompts.Info("VNC sessions aren't in this build yet",
                         "SSH, RDP and file transfer work today. The VNC pane is still being ported from the Mac app.");
            return;
        }

        var place = workspace is not null && target is not null ? (Workspace: workspace, Pane: target) : PlaceForNewSession();
        var panes = place.Workspace.Panes;
        var pane = place.Pane;
        if (connection.Kind == ConnectionKind.Rdp)
        {
            var desktop = new RdpPane(connection);
            pane.SetContent(desktop);
            panes.SetFocus(pane.Id, activate: true);
            Connect(desktop);
            return;
        }

        var session = new TerminalPane(connection);
        pane.SetContent(session);
        panes.SetFocus(pane.Id, activate: true);
        Connect(session);
    }

    /// <summary>
    /// Opens a file browser: SFTP for SSH and SFTP connections, FTP or FTPS
    /// for those kinds.
    /// </summary>
    internal void OpenFiles(Connection connection, Workspace? workspace = null, PaneView? target = null)
    {
        if (!connection.Kind.UsesSsh() && !connection.Kind.IsFileTransfer())
        {
            Prompts.Info("File browsing needs SSH or FTP",
                         $"This connection is {connection.Kind.Label()}. Create a File Transfer connection for the host instead.");
            return;
        }
        var place = workspace is not null && target is not null ? (Workspace: workspace, Pane: target) : PlaceForNewSession();
        var panes = place.Workspace.Panes;
        var pane = place.Pane;
        var files = new FileBrowserPane(connection);
        pane.SetContent(files);
        panes.SetFocus(pane.Id, activate: true);
        Connect(files);
    }

    // Finding a session's credentials and starting it: when it is opened,
    // and each time it is reconnected. Opening and reconnecting share these;
    // a reconnect has no credential path of its own, and no pane keeps
    // credentials for it.

    private static async void Connect(TerminalPane session)
    {
        try
        {
            var resolved = await CredentialResolver.SshAuthAsync(session.Connection);
            if (resolved is null) session.Cancelled();
            else session.Start(resolved.Username, resolved.Auth);
        }
        catch (VaultException e) when (e.IsCancellation)
        {
            session.Cancelled();
        }
        catch (Exception e)
        {
            session.Failed(Errors.Describe(e));
        }
    }

    private static async void Connect(RdpPane desktop)
    {
        try
        {
            var resolved = await CredentialResolver.PasswordAuthAsync(desktop.Connection);
            if (resolved is null) desktop.Cancelled();
            else desktop.Start(resolved.FullUsername, resolved.Password);
        }
        catch (VaultException e) when (e.IsCancellation)
        {
            desktop.Cancelled();
        }
        catch (Exception e)
        {
            desktop.Failed(Errors.Describe(e));
        }
    }

    private static async void Connect(FileBrowserPane files)
    {
        var connection = files.Connection;
        try
        {
            if (connection.Kind.UsesSsh())
            {
                var resolved = await CredentialResolver.SshAuthAsync(connection);
                if (resolved is null) files.Cancelled();
                else files.Start(resolved.Username, resolved.Auth);
            }
            else
            {
                var resolved = await CredentialResolver.FtpAuthAsync(connection);
                if (resolved is null) files.Cancelled();
                else files.StartFtp(resolved.Value.Username, resolved.Value.Password, secure: connection.Kind == ConnectionKind.Ftps);
            }
        }
        catch (VaultException e) when (e.IsCancellation)
        {
            files.Cancelled();
        }
        catch (Exception e)
        {
            files.Failed(Errors.Describe(e));
        }
    }

    // ----- Reconnecting -----

    /// <summary>
    /// Connects a pane's session again where it is: a session that is over
    /// (cut off, ended by its host, failed) and one that is running (a host
    /// that has locked takes a new connection straight to the desktop). The
    /// connection is taken as it is saved now, and its credentials are found
    /// again as when it was opened: a pane whose session is over keeps none.
    /// </summary>
    internal void Reconnect(Workspace workspace, PaneView pane, bool asking = true)
    {
        if (pane.Content is not { CanReconnect: true } content) return;
        if (asking && content.ReconnectWarning is { } warning)
        {
            if (!Prompts.Confirm($"Reconnect “{content.TabTitle}”?", warning, "Reconnect")) return;
            // The question took a while: the session may have gone meanwhile, or its pane.
            if (!ReferenceEquals(pane.Content, content) || !content.CanReconnect) return;
        }
        workspace.Panes.SetFocus(pane.Id, activate: true);
        Log.Info($"reconnect: {content.TabTitle}: connecting again ({(content.IsLive ? "it was running" : "it was over")})");
        switch (content)
        {
            case TerminalPane session:
                session.PrepareToReconnect(Saved(session.Connection));
                Connect(session);
                break;
            case RdpPane desktop:
                desktop.PrepareToReconnect(Saved(desktop.Connection));
                Connect(desktop);
                break;
            case FileBrowserPane files:
                files.PrepareToReconnect(Saved(files.Connection));
                Connect(files);
                break;
        }
    }

    /// <summary>The connection as it is saved now (see <see cref="Reconnecting.Saved"/>).</summary>
    private Connection Saved(Connection opened) => Reconnecting.Saved(opened, model.Connections);

    /// <summary>
    /// Opens a terminal on this PC: a window of the user's Windows Terminal
    /// with <paramref name="profile"/> (null: its default profile), shown in
    /// a pane.
    /// </summary>
    internal void OpenLocalTerminal(string? profile = null)
    {
        var place = PlaceForNewSession();
        var terminal = new LocalTerminalPane(profile);
        place.Pane.SetContent(terminal);
        place.Workspace.Panes.SetFocus(place.Pane.Id, activate: true);
    }

    public void EditConnection(Connection? connection, string? folder)
    {
        var draft = connection is null ? new ConnectionDraft() : new ConnectionDraft(connection);
        if (connection is null && folder is not null)
        {
            draft.Folder = folder;
            // A folder that hands down a credential is the natural default.
            if (model.InheritedCredential(folder) is not null) draft.AuthMethod = AuthMethod.Folder;
        }
        new ConnectionEditor(model, draft) { Owner = this }.ShowDialog();
    }

    public void DeleteConnection(Connection connection)
    {
        if (!Prompts.Confirm($"Delete “{connection.Name}”?",
                             "This removes the connection from the sidebar. Open sessions are not affected.", "Delete"))
        {
            return;
        }
        try { model.Delete(connection); }
        catch (Exception e) { Prompts.Error("Couldn't delete the connection", Errors.Describe(e)); }
    }

    // ----- Credentials -----

    public void EditCredential(Credential? credential, string? folder)
    {
        var draft = credential is null ? new CredentialDraft() : new CredentialDraft(credential);
        if (credential is null && folder is not null) draft.Folder = folder;
        new CredentialEditor(model, draft) { Owner = this }.ShowDialog();
    }

    public void DeleteCredential(Credential credential)
    {
        var users = model.Store.ConnectionsUsingCredential(credential.Id);
        var folders = model.Store.FoldersUsingCredential(credential.Id);
        var message = credential.Kind is CredentialKind.Vault
            ? "The stored secret is deleted from the vault."
            : "The credential is removed from Toolbox.";
        if (users.Length > 0)
        {
            message += $" {users.Length} connection{(users.Length == 1 ? "" : "s")} still reference it and will ask for a password instead.";
        }
        if (folders.Length > 0)
        {
            message += $" {folders.Length} folder{(folders.Length == 1 ? " passes" : "s pass")} it down to connections; they lose it.";
        }
        if (!Prompts.Confirm($"Delete “{credential.Name}”?", message, "Delete")) return;
        try { model.DeleteCredential(credential); }
        catch (Exception e) { Prompts.Error("Couldn't delete the credential", Errors.Describe(e)); }
    }

    // ----- Providers -----

    public void EditProvider(Provider? provider, string? folder)
    {
        var draft = provider is null ? new ProviderDraft() : new ProviderDraft(provider, model);
        if (provider is null && folder is not null) draft.Parent = folder;
        var editor = new ProviderEditor(model, draft) { Owner = this };
        if (editor.ShowDialog() == true && editor.SyncRequested && editor.Saved is { } saved)
        {
            SyncProvider(saved);
        }
    }

    public void DeleteProvider(Provider provider)
    {
        if (!Prompts.Confirm($"Delete “{provider.Name}”?",
                             "Everything it generated is removed from the sidebar too.", "Delete"))
        {
            return;
        }
        try { model.DeleteProvider(provider); }
        catch (Exception e) { Prompts.Error("Couldn't delete the provider", Errors.Describe(e)); }
    }

    public async void SyncProvider(Provider provider) =>
        await ProviderSync.Shared.SyncAsync(provider, interactive: true);

    // ----- Folders -----

    public void NewFolder(string? parent)
    {
        var location = parent is null ? "At the top level" : $"Inside {FolderPath.Leaf(parent)}";
        var name = Prompts.AskText("New Folder", location, "untitled folder", "Create");
        if (string.IsNullOrWhiteSpace(name)) return;
        try { model.AddFolder(FolderPath.Join(parent, name)); }
        catch (Exception e) { Prompts.Error("Couldn't create the folder", Errors.Describe(e)); }
    }

    public void RenameFolder(string path)
    {
        var leaf = FolderPath.Leaf(path);
        var name = Prompts.AskText("Rename Folder", path, leaf, "Rename");
        if (string.IsNullOrWhiteSpace(name) || name == leaf) return;
        try { model.RenameFolder(path, FolderPath.Join(FolderPath.Parent(path), name)); }
        catch (Exception e) { Prompts.Error("Couldn't rename the folder", Errors.Describe(e)); }
    }

    public void DeleteFolder(string path)
    {
        if (!Prompts.Confirm($"Delete folder “{FolderPath.Leaf(path)}”?", "Only empty folders can be deleted.", "Delete"))
        {
            return;
        }
        try { model.DeleteFolder(path); }
        catch (Exception e) { Prompts.Error("Couldn't delete the folder", Errors.Describe(e)); }
    }

    public void SetFolderCredential(string path) =>
        new FolderCredentialDialog(model, path) { Owner = this }.ShowDialog();

    // ----- Launch arguments -----

    /// <summary>
    /// <c>--connect &lt;name or id&gt;</c> opens that connection on launch and
    /// <c>--files &lt;name or id&gt;</c> its file browser (both may repeat). The
    /// rest are testing aids for the end-to-end harness: each drives a path a
    /// person would reach with the mouse.
    /// </summary>
    internal void RunLaunchArguments()
    {
        var args = App.Arguments;
        for (var i = 0; i + 1 < args.Count; i++)
        {
            if (args[i] is not ("--connect" or "--files")) continue;
            var wanted = args[i + 1];
            var connection = model.FindConnection(wanted);
            if (connection is null)
            {
                Log.Warn($"{args[i]}: no connection named {wanted}");
                continue;
            }
            if (args[i] == "--connect") Open(connection);
            else OpenFiles(connection);
        }

        // A terminal on this PC, the way File > New Local Terminal opens one (may repeat).
        foreach (var _ in args.Where(a => a == "--local-terminal")) OpenLocalTerminal();

        // The same with one of Windows Terminal's profiles, by name.
        if (App.Value("--local-terminal-profile") is { } terminalProfile) OpenLocalTerminal(terminalProfile);

        // Move the focused pane into a fresh workspace tab (it has to share
        // its workspace with another pane, or there is nothing to gain).
        if (App.HasFlag("--demo-move")) After(1.5, MovePaneToNewWorkspace);

        // Bring every other workspace's sessions into the first one, the way
        // Move Pane to Workspace does.
        if (App.HasFlag("--demo-merge"))
        {
            After(3, () =>
            {
                var first = workspaces[0];
                foreach (var other in workspaces.Skip(1).ToList())
                {
                    while (other.Panes.Panes.FirstOrDefault(p => p.Content is not null) is { } pane) MovePane(other, pane, first);
                }
            });
        }

        // Show the nth workspace tab (from 1) after 3 s and the last one
        // again after 6 s, to see what a session shows after its tab was out
        // of sight.
        if (int.TryParse(App.Value("--demo-select-tab"), out var number))
        {
            After(3, () =>
            {
                if (number < 1 || number > workspaces.Count)
                {
                    Log.Warn($"--demo-select-tab: there is no tab {number}");
                    return;
                }
                var back = workspaces[^1];
                Select(workspaces[number - 1]);
                After(3, () => { if (workspaces.Contains(back)) Select(back); });
            });
        }

        // Search the focused terminal for a text, the way Edit > Find does
        // once something is typed into its bar, and log what was found.
        if (App.Value("--demo-find") is { } findText)
        {
            After(4, () =>
            {
                if (FocusedSearchable is { } searchable) searchable.FindDemo(findText);
                else Log.Warn("--demo-find: the focused pane is not a terminal");
            });
        }

        // Take the nth workspace (from 1, in the order opened) out of the tab
        // row after 3 s, as its tab's Move to New Window does and as dragging
        // the tab out does; and put it back after 6 s, as Move Window Back to
        // Tabs does.
        if (int.TryParse(App.Value("--demo-detach-tab"), out var detach))
        {
            After(3, () =>
            {
                if (detach < 1 || detach > opened.Count)
                {
                    Log.Warn($"--demo-detach-tab: there is no tab {detach}");
                    return;
                }
                var workspace = opened[detach - 1];
                MoveToOwnWindow(workspace);
                Log.Info(workspace.Window is null
                    ? $"detach-tab: tab {detach} ({workspace.Title}) stayed a tab"
                    : $"detach-tab: tab {detach} ({workspace.Title}) is a window of its own");
            });
        }
        if (int.TryParse(App.Value("--demo-rejoin-tabs"), out var rejoin))
        {
            After(6, () =>
            {
                if (rejoin < 1 || rejoin > opened.Count)
                {
                    Log.Warn($"--demo-rejoin-tabs: there is no tab {rejoin}");
                    return;
                }
                var workspace = opened[rejoin - 1];
                MoveBackToTabs(workspace);
                Log.Info($"rejoin-tabs: tab {rejoin} ({workspace.Title}) is {(workspace.Window is null ? "a tab" : "still a window of its own")}");
            });
        }

        // Open the entry of that name in the first file browser after 3 s,
        // as a double-click does: a folder to be in when the browser is
        // reconnected.
        if (App.Value("--demo-files-open") is { } entryName)
        {
            After(3, () =>
            {
                var browser = AllWorkspaces.SelectMany(w => w.Panes.Contents).OfType<FileBrowserPane>().FirstOrDefault();
                if (browser?.Model.Entries.FirstOrDefault(e => e.Name == entryName) is { } entry) browser.Model.Open(entry);
                else Log.Warn($"--demo-files-open: no file browser shows {entryName}");
            });
        }

        // Reconnect every session after that many seconds, and log what a
        // right-click in each pane comes to.
        if (double.TryParse(App.Value("--demo-reconnect"), System.Globalization.CultureInfo.InvariantCulture, out var reconnectAfter))
        {
            After(reconnectAfter, DemoReconnect);
        }

        // Rename a provider the way its editor would, and log where its
        // folder went (or why it stayed).
        if (App.Values("--demo-provider-rename", 2) is [var renameId, var renameTo])
        {
            After(3, () => _ = DemoProviderRenameAsync(renameId, renameTo));
        }

        // Rename or move a folder.
        if (App.Values("--demo-folder-rename", 2) is [var folderFrom, var folderTo])
        {
            After(3, () =>
            {
                try { Log.Info($"folder-rename: {folderFrom} -> {model.RenameFolder(folderFrom, folderTo)}"); }
                catch (Exception e) { Log.Warn($"folder-rename: refused: {Errors.Describe(e)}"); }
            });
        }

        // Close the focused pane shortly after launch, the way its close button would.
        if (App.HasFlag("--demo-close")) After(3, () => Panes.ClosePane(Panes.FocusedPane.Id));

        // Split the focused pane shortly after launch, which resizes what is in it.
        if (App.HasFlag("--demo-split")) After(3, () => Panes.Split(SplitAxis.Horizontal));

        // Open an editor straight away.
        if (App.Value("--edit-connection") is { } editConnection)
        {
            After(0.3, () => EditConnection(editConnection == "new" ? null : model.FindConnection(editConnection), null));
        }
        if (App.Value("--edit-credential") is { } editCredential)
        {
            After(0.3, () => EditCredential(
                editCredential == "new" ? null : model.Credentials.FirstOrDefault(c => c.Id == editCredential || c.Name == editCredential), null));
        }
        if (App.Value("--edit-provider") is { } editProvider)
        {
            After(0.3, () => EditProvider(
                editProvider == "new" ? null : model.Providers.FirstOrDefault(p => p.Id == editProvider || p.Name == editProvider), null));
        }
        if (App.Value("--set-folder-credential") is { } folder) After(0.3, () => SetFolderCredential(folder));

        // Exercise a provider-owned account's save and removal.
        if (App.Value("--demo-provider-account") is { } providerId && model.Provider(providerId) is { } provider)
        {
            _ = DemoProviderAccountAsync(provider);
        }

        // Put a password of each kind a user can type in into the vault, and
        // open the editor named on it: "connection", "credential" or
        // "provider". The eye in that editor is then pressed by whoever
        // drives the run.
        if (App.Value("--demo-secrets") is { } secretsEditor) After(0.3, () => _ = DemoSecretsAsync(secretsEditor));

        // Unlock the vault right away and log how it went.
        if (App.HasFlag("--unlock-vault")) _ = DemoUnlockAsync();
    }

    private void After(double seconds, Action action)
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            action();
        };
        timer.Start();
    }

    /// <summary>
    /// The check for reconnecting, without a mouse. Goes through every pane
    /// of every workspace and logs one <c>reconnect:</c> line for each:
    /// whether its session is running, over, or not to be reconnected now;
    /// what a right-click in the pane comes to (the pane's menu with its
    /// items, or the session's own business); and the items of the menu
    /// behind the strip above the session, where one that is greyed out
    /// says so. Then it reconnects every session that can be, as the menu's
    /// Reconnect does, without the question a running shell is ended with.
    ///
    /// The right-click is not made: the line says what the pane decides
    /// about one (the same test the mouse handler makes), and no menu is put
    /// on screen.
    /// </summary>
    private void DemoReconnect()
    {
        foreach (var workspace in AllWorkspaces.ToList())
        {
            foreach (var pane in workspace.Panes.Panes.ToList())
            {
                if (pane.Content is not { } content) continue;
                var state = content.IsLive ? "running" : content.AwaitsReconnect ? "over" : "not to be reconnected now";
                var menu = PaneMenuEntries(workspace, pane) is { } entries ? PaneMenuPlan.Describe(entries) : "none";
                var rightClick = pane.RightClickIsForThePane ? $"the pane's menu {menu}" : "left to the session";
                Log.Info($"reconnect: {content.TabTitle}: {state}; a right-click in it: {rightClick}; the strip's menu: {menu}");
                if (content.CanReconnect) Reconnect(workspace, pane, asking: false);
            }
        }
    }

    private static async Task DemoUnlockAsync()
    {
        try
        {
            await VaultManager.Shared.UnlockedVaultAsync();
            Log.Info("vault unlocked");
        }
        catch (Exception e)
        {
            Log.Warn($"vault unlock failed: {e.Message}");
        }
    }

    private async Task DemoProviderRenameAsync(string wanted, string name)
    {
        var provider = model.Providers.FirstOrDefault(p => p.Id == wanted || p.Name == wanted);
        if (provider is null)
        {
            Log.Warn($"provider-rename: no provider with id {wanted}");
            return;
        }
        var draft = new ProviderDraft(provider, model) { Name = name };
        if (draft.ValidationError is { } problem)
        {
            Log.Warn($"provider-rename: refused by the editor: {problem}");
            return;
        }
        try
        {
            var stored = await model.SaveProviderAsync(draft);
            Log.Info($"provider-rename: {provider.Folder} -> {stored.Folder}, named {stored.Name}");
        }
        catch (Exception e)
        {
            Log.Warn($"provider-rename: refused: {Errors.Describe(e)}");
        }
    }

    /// <summary>
    /// For a run against a test store only: it writes to the store and the
    /// vault. Stores a connection with its own password, a vault credential
    /// with a password and a key passphrase, and a password for the first
    /// Active Directory provider's bind account, then opens one editor.
    /// </summary>
    private async Task DemoSecretsAsync(string editor)
    {
        if (AppPaths.UsesDefaultStore)
        {
            Log.Warn("--demo-secrets: ignored, this is not a run against a test store");
            return;
        }
        try
        {
            var connection = await model.SaveAsync(
                new Connection(
                    Id: "stored-local", Name: "Stored password (fixture)", Kind: ConnectionKind.Rdp, Host: "127.0.0.1", Port: 3390,
                    Username: "demo", Auth: new AuthKind.StoredPassword(), Folder: null, Tags: [], Source: null),
                "fixture-password");
            var credential = await model.SaveCredentialAsync(
                new Credential(
                    Id: "vault-fixture", Name: "Vault login (fixture)", Username: @"CORP\jdoe", Kind: new CredentialKind.Vault(),
                    Folder: null, HasPrivateKey: false, Tags: [], Source: null),
                new Secret("fixture-password", null, "fixture-passphrase"));
            var provider = model.Providers.FirstOrDefault(p => p.Kind is ProviderKind.ActiveDirectory);
            if (provider is not null)
            {
                var draft = new ProviderDraft(provider, model);
                draft.Bind.Mode = RoleMode.Specify;
                draft.Bind.Username = @"CORP\svc-toolbox";
                draft.Bind.Password = "fixture-bind-password";
                provider = await model.SaveProviderAsync(draft);
            }
            Log.Info($"demo-secrets: stored for {connection.Id}, {credential.Id} and {provider?.Id ?? "no provider"}");
            switch (editor)
            {
                case "connection": EditConnection(connection, null); break;
                case "credential": EditCredential(credential, null); break;
                case "provider" when provider is not null: EditProvider(provider, null); break;
                default: Log.Warn($"--demo-secrets: no editor called {editor}"); break;
            }
        }
        catch (Exception e)
        {
            Log.Warn($"demo-secrets: failed: {Errors.Describe(e)}");
        }
    }

    private async Task DemoProviderAccountAsync(Provider provider)
    {
        try
        {
            var draft = new ProviderDraft(provider, model);
            draft.Bind.Mode = RoleMode.Specify;
            draft.Bind.Username = @"CORP\svc-toolbox";
            draft.Bind.Password = "fixture-password";
            await model.SaveProviderAsync(draft);
            var managed = model.ManagedCredentials(provider.Id);
            var managedId = ProviderRole.Bind.ManagedId(provider.Id);
            var stored = VaultManager.Shared.Vault.GetSecret(managedId);
            Log.Info($"provider-account: saved; managed=[{string.Join(",", managed.Select(c => c.Id))}] " +
                     $"folder={managed.FirstOrDefault()?.Folder ?? "-"} vaultPasswordStored={stored.Password == "fixture-password"}");

            draft = new ProviderDraft(model.Provider(provider.Id)!, model);
            Log.Info($"provider-account: reloaded draft mode={draft.Bind.Mode} hasStored={draft.Bind.HasStored}");
            draft.Bind.Mode = RoleMode.Existing;
            draft.Bind.CredentialId = "op-fake:i1";
            await model.SaveProviderAsync(draft);
            var after = model.ManagedCredentials(provider.Id);
            var bindNow = (model.Provider(provider.Id)?.Kind as ProviderKind.ActiveDirectory)?.BindCredentialId;
            var gone = !VaultManager.Shared.Vault.HasSecret(managedId);
            Log.Info($"provider-account: switched; managed=[{string.Join(",", after.Select(c => c.Id))}] " +
                     $"bind={bindNow ?? "-"} vaultSecretRemoved={gone}");
        }
        catch (Exception e)
        {
            Log.Warn($"provider-account: failed: {Errors.Describe(e)}");
        }
    }
}
