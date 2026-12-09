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
    /// Where a new session goes when nobody chose a pane for it: a tab at
    /// the end of the strip of the pane that has the focus, in the workspace
    /// it was asked for in. Never a new pane and never another workspace:
    /// putting sessions side by side is left to the user (drag a tab or a
    /// connection onto the edge of a pane, or split and open into the empty
    /// pane), and so is opening a second workspace. (The owner asked for
    /// this on the Mac, 2026-12-09: "all sessions for ftp, ssh, terminals
    /// and rdp should open in the same workspace and the user will choose
    /// to open a new one if desired". Do not split by yourself when a
    /// session opens, and do not open a workspace the user did not ask for.)
    ///
    /// A window of its session only is not where sessions collect, unless
    /// the user made room there (an empty pane). The next one goes where it
    /// would from the workspace window in front, or into a workspace window
    /// of its own when there is none.
    /// </summary>
    private (MainWindow Window, PaneView Pane) PlaceForNewSession()
    {
        if (WorkspaceRules.SendsNewSessionsElsewhere(standsAlone, panes.FocusedPane.Tabs.Count))
        {
            if (FrontWhole is { } home) return home.PlaceForNewSession();
            var workspace = NewWorkspace();
            return (workspace, workspace.panes.FocusedPane);
        }
        return (this, panes.FocusedPane);
    }

    /// <summary>The same, with that workspace's window in front when it is another.</summary>
    private (MainWindow Window, PaneView Pane) PlaceInFront()
    {
        var place = PlaceForNewSession();
        if (!ReferenceEquals(place.Window, this) && !place.Window.IsActive)
        {
            if (place.Window.WindowState == WindowState.Minimized) place.Window.WindowState = WindowState.Normal;
            place.Window.Activate();
        }
        return place;
    }

    /// <summary>Puts a session into a pane of this window, as a new tab that is showing.</summary>
    private void Put(IPaneContent content, PaneView pane)
    {
        pane.Add(new SessionTab(content));
        panes.SetFocus(pane.Id, activate: true);
    }

    /// <summary>Opens a connection as a tab of <paramref name="target"/>, a pane of this window; without one, where new sessions go.</summary>
    internal void Open(Connection connection, PaneView? target = null)
    {
        if (connection.Kind.IsFileTransfer())
        {
            OpenFiles(connection, target);
            return;
        }
        if (connection.Kind == ConnectionKind.Vnc)
        {
            Prompts.Info("VNC sessions aren't in this build yet",
                         "SSH, RDP and file transfer work today. The VNC pane is still being ported from the Mac app.");
            return;
        }
        if (target is null)
        {
            var place = PlaceInFront();
            place.Window.Open(connection, place.Pane);
            return;
        }
        if (connection.Kind == ConnectionKind.Rdp)
        {
            var desktop = new RdpPane(connection);
            Put(desktop, target);
            Connect(desktop);
            return;
        }
        var session = new TerminalPane(connection);
        Put(session, target);
        Connect(session);
    }

    /// <summary>
    /// Opens a file browser: SFTP for SSH and SFTP connections, FTP or FTPS
    /// for those kinds.
    /// </summary>
    internal void OpenFiles(Connection connection, PaneView? target = null)
    {
        if (!connection.Kind.UsesSsh() && !connection.Kind.IsFileTransfer())
        {
            Prompts.Info("File browsing needs SSH or FTP",
                         $"This connection is {connection.Kind.Label()}. Create a File Transfer connection for the host instead.");
            return;
        }
        if (target is null)
        {
            var place = PlaceInFront();
            place.Window.OpenFiles(connection, place.Pane);
            return;
        }
        var files = new FileBrowserPane(connection);
        Put(files, target);
        Connect(files);
    }

    /// <summary>
    /// Opens a terminal on this PC: a window of the user's Windows Terminal
    /// with <paramref name="profile"/> (null: its default profile), shown in
    /// a tab.
    /// </summary>
    internal void OpenLocalTerminal(string? profile = null, PaneView? target = null)
    {
        if (target is null)
        {
            var place = PlaceInFront();
            place.Window.OpenLocalTerminal(profile, place.Pane);
            return;
        }
        Put(new LocalTerminalPane(profile), target);
    }

    // Finding a session's credentials and starting it: when it is opened,
    // and each time it is reconnected. Opening and reconnecting share these;
    // a reconnect has no credential path of its own, and no session keeps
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
    /// Connects a tab's session again where it is: a session that is over
    /// (cut off, ended by its host, failed) and one that is running (a host
    /// that has locked takes a new connection straight to the desktop). The
    /// tab is shown first. The connection is taken as it is saved now, and
    /// its credentials are found again as when it was opened: a session that
    /// is over keeps none.
    /// </summary>
    internal void Reconnect(SessionTab tab, bool asking = true)
    {
        var content = tab.Content;
        if (!content.CanReconnect || panes.PaneHolding(tab) is not { } pane) return;
        if (asking && content.ReconnectWarning is { } warning)
        {
            if (!Prompts.Confirm($"Reconnect “{content.TabTitle}”?", warning, "Reconnect")) return;
            // The question took a while: the session may have gone meanwhile, or its tab.
            if (!pane.Holds(tab) || !content.CanReconnect) return;
        }
        pane.Select(tab);
        panes.SetFocus(pane.Id, activate: true);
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

    /// <summary>The tabs of this window, pane after pane in the order of the layout, as they are right now.</summary>
    private List<(PaneView Pane, SessionTab Tab)> NumberedTabs() =>
        panes.Panes.SelectMany(pane => pane.Tabs.Select(tab => (pane, tab))).ToList();

    /// <summary>The nth tab of this window, counted from 1 (see <see cref="NumberedTabs"/>); a warning in the log when there is none.</summary>
    private (PaneView Pane, SessionTab Tab)? NumberedTab(int number, string aid)
    {
        var tabs = NumberedTabs();
        if (number >= 1 && number <= tabs.Count) return tabs[number - 1];
        Log.Warn($"{aid}: there is no tab {number}");
        return null;
    }

    /// <summary>
    /// <c>--connect &lt;name or id&gt;</c> opens that connection on launch and
    /// <c>--files &lt;name or id&gt;</c> its file browser (both may repeat). The
    /// rest are testing aids for the end-to-end harness: each drives a path a
    /// person would reach with the mouse. The aids that name a tab count the
    /// tabs of the first workspace from 1, pane after pane in the order of
    /// the layout, as they are at that moment; panes are counted the same
    /// way, and windows in the order they were opened.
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

        // Do Split Right after 2 s, which makes an empty pane beside the one
        // that has the focus and resizes what is in that one. A second ahead
        // of --demo-drop, which can then put a tab into the empty pane.
        if (App.HasFlag("--demo-split"))
        {
            After(2, () =>
            {
                panes.Split(SplitAxis.Horizontal);
                Log.Info($"split: {panes.Describe()}");
            });
        }

        // Let a tab or a sidebar connection go on a pane as a drag does,
        // without a mouse: --demo-drop <tab number or connection id> <pane>
        // <left|right|top|bottom|center|strip> (may repeat). The first after
        // 3 s, each further one 1.5 s later.
        var drops = Enumerable.Range(0, args.Count).Where(i => args[i] == "--demo-drop" && i + 3 < args.Count)
            .Select(i => (What: args[i + 1], Pane: args[i + 2], Place: args[i + 3])).ToList();
        for (var i = 0; i < drops.Count; i++)
        {
            var drop = drops[i];
            After(3 + i * 1.5, () => DemoDrop(drop.What, drop.Pane, drop.Place));
        }

        // Let the nth tab go outside every window after 3 s, which makes it
        // a window of its own.
        if (int.TryParse(App.Value("--demo-drag-out"), out var dragOut))
        {
            After(3, () =>
            {
                if (NumberedTab(dragOut, "--demo-drag-out") is not { } found) return;
                var outside = PointOutsideEveryWindow();
                Log.Info($"drag-out: tab {dragOut} ({found.Tab.Title}) let go at {(int)outside.X},{(int)outside.Y}, outside every window");
                panes.TabLetGo(found.Tab, outside);
            });
        }

        // Show the nth tab after 3 s, as a click on it does, and the last
        // one of its pane again after 6 s, to see what a session shows after
        // its tab was out of sight. --demo-select-tab-stay leaves it at the
        // first of the two.
        if (int.TryParse(App.Value("--demo-select-tab"), out var select))
        {
            After(3, () =>
            {
                if (NumberedTab(select, "--demo-select-tab") is not { } found) return;
                panes.SetFocus(found.Pane.Id, activate: false);
                found.Pane.Select(found.Tab, takingKeyboard: true);
                Log.Info($"select-tab: tab {select} ({found.Tab.Title}) is showing");
                if (App.HasFlag("--demo-select-tab-stay")) return;
                After(3, () =>
                {
                    if (!panes.Owns(found.Pane) || found.Pane.Tabs.Count == 0) return;
                    panes.SetFocus(found.Pane.Id, activate: false);
                    found.Pane.Select(found.Pane.Tabs[^1], takingKeyboard: true);
                });
            });
        }

        // Do Window > Show Next Tab after 6 s (after the drops of --demo-drop).
        if (App.HasFlag("--demo-next-tab"))
        {
            After(6, () =>
            {
                var before = panes.FocusedPane.SelectedTab?.Title ?? "-";
                panes.FocusedPane.SelectNeighbor(1);
                Log.Info($"next-tab: {before} -> {panes.FocusedPane.SelectedTab?.Title ?? "-"}");
            });
        }

        // Close the nth tab after 6 s (after the drops of --demo-drop), as
        // its × does, without the question.
        if (int.TryParse(App.Value("--demo-close-tab"), out var closeTab))
        {
            After(6, () =>
            {
                if (NumberedTab(closeTab, "--demo-close-tab") is not { } found) return;
                Log.Info($"close-tab: tab {closeTab} ({found.Tab.Title})");
                CloseTab(found.Tab, found.Pane, asking: false);
            });
        }

        // Open a second workspace after 2 s, as File > New Workspace does,
        // and move the nth tab of the first one into the newest after 4 s,
        // as Move to Workspace in the tab's menu does.
        if (App.HasFlag("--demo-new-workspace"))
        {
            After(2, () =>
            {
                NewWorkspace();
                Log.Info($"new-workspace: {all.Count} windows");
            });
        }
        if (int.TryParse(App.Value("--demo-move-tab"), out var moveTab))
        {
            After(4, () =>
            {
                var target = all.LastOrDefault(w => !ReferenceEquals(w, this) && !w.standsAlone);
                if (NumberedTab(moveTab, "--demo-move-tab") is not { } found || target is null)
                {
                    Log.Warn($"--demo-move-tab: there is no tab {moveTab}, or no other workspace");
                    return;
                }
                var moved = target.panes.DropTab(found.Tab.Id, target.panes.FocusedPane, PaneDrop.Strip(int.MaxValue));
                Log.Info($"move-tab: tab {moveTab} ({found.Tab.Title}) to window {all.IndexOf(target) + 1}: {(moved ? "moved" : "refused")}");
            });
        }

        // Type into the toolbar's search field after 3 s and a second later
        // press Return there (--demo-search-open: and, a second after that,
        // Return in the list, which opens what is selected). One "search:"
        // line each.
        if (App.Value("--demo-search") is { } searchText)
        {
            void Report(string step) =>
                Log.Info($"search: {step}: toolbar=\"{SearchBox.Text}\" sidebar=\"{Sidebar.FilterText}\" {Sidebar.ListDescription}");
            After(3, () =>
            {
                SearchBox.Focus();
                SearchBox.Text = searchText;
                Report("typed");
                After(1, () =>
                {
                    Sidebar.TakeKeyboardInList();
                    // The list takes the keyboard once it has caught up.
                    After(0.4, () => Report("Return in the field"));
                    if (!App.HasFlag("--demo-search-open")) return;
                    After(1, () =>
                    {
                        Sidebar.PressReturnInList();
                        Report("Return in the list");
                    });
                });
            });
        }

        // Search the focused terminal for a text, the way Edit > Find does
        // once something is typed into its bar, and log what was found.
        if (App.Value("--demo-find") is { } findText)
        {
            After(4, () =>
            {
                if (FocusedSearchable is { } searchable) searchable.FindDemo(findText);
                else Log.Warn("--demo-find: the session showing in the focused pane is not a terminal");
            });
        }

        // Make the nth tab a window of its own after 3 s, as Move Tab to New
        // Window does. That window is the newest: the second, when there was
        // one before.
        if (int.TryParse(App.Value("--demo-detach-tab"), out var detach))
        {
            After(3, () =>
            {
                if (NumberedTab(detach, "--demo-detach-tab") is not { } found) return;
                var title = found.Tab.Title;
                var made = Detach(found.Tab);
                Log.Info($"detach-tab: tab {detach} ({title}) {(made is null ? "was left where it is" : "is a window of its own; " + made.ChromeDescription)}");
            });
        }

        // Open a local terminal after 5 s the way File > New Local Terminal
        // does with the nth window (from 1, in the order opened) in front:
        // to see where a session goes that is opened from a window of its
        // session only.
        if (int.TryParse(App.Value("--demo-terminal-from"), out var terminalFrom))
        {
            After(5, () =>
            {
                if (terminalFrom < 1 || terminalFrom > all.Count)
                {
                    Log.Warn($"--demo-terminal-from: there is no window {terminalFrom}");
                    return;
                }
                all[terminalFrom - 1].OpenLocalTerminal();
            });
        }

        // Ask for the sidebar of the nth window after 5 s, as View > Toggle
        // Sidebar and a session-only window's "Show Sidebar" do.
        if (int.TryParse(App.Value("--demo-toggle-sidebar"), out var toggle))
        {
            After(5, () =>
            {
                if (toggle < 1 || toggle > all.Count)
                {
                    Log.Warn($"--demo-toggle-sidebar: there is no window {toggle}");
                    return;
                }
                var window = all[toggle - 1];
                window.ToggleSidebar();
                Log.Info($"toggle-sidebar: window {toggle}: {window.ChromeDescription}");
            });
        }

        // Send the nth window back to the tabs after 6 s, as Move Window
        // Back to Tabs does.
        if (int.TryParse(App.Value("--demo-rejoin-tabs"), out var rejoin))
        {
            After(6, () =>
            {
                if (rejoin < 1 || rejoin > all.Count)
                {
                    Log.Warn($"--demo-rejoin-tabs: there is no window {rejoin}");
                    return;
                }
                var window = all[rejoin - 1];
                var could = window.CanRejoinTabs;
                window.RejoinTabs();
                Log.Info($"rejoin-tabs: window {rejoin}: {(could ? "its sessions went back to the tabs" : "it is not a window of its session only, or there is no workspace to go back to")}");
            });
        }

        // Open the entry of that name in the first file browser after 3 s,
        // as a double-click does: a folder to be in when the browser is
        // reconnected.
        if (App.Value("--demo-files-open") is { } entryName)
        {
            After(3, () =>
            {
                var browser = all.SelectMany(w => w.panes.Contents).OfType<FileBrowserPane>().FirstOrDefault();
                if (browser?.Model.Entries.FirstOrDefault(e => e.Name == entryName) is { } entry) browser.Model.Open(entry);
                else Log.Warn($"--demo-files-open: no file browser shows {entryName}");
            });
        }

        // Reconnect every session after that many seconds, and log what a
        // right-click in each comes to.
        if (double.TryParse(App.Value("--demo-reconnect"), System.Globalization.CultureInfo.InvariantCulture, out var reconnectAfter))
        {
            After(reconnectAfter, DemoReconnect);
        }

        // Give the first workspace's window that size after 7 s, as dragging
        // its corner does in the end: what the panes make of the room, and
        // what a remote desktop makes of its pane's new size.
        if (App.Values("--demo-window-size", 2) is [var widthText, var heightText] &&
            double.TryParse(widthText, System.Globalization.CultureInfo.InvariantCulture, out var newWidth) &&
            double.TryParse(heightText, System.Globalization.CultureInfo.InvariantCulture, out var newHeight))
        {
            After(7, () =>
            {
                if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
                Width = newWidth;
                Height = newHeight;
                After(0.5, () => Log.Info($"window-size: {newWidth}x{newHeight}; panes {panes.DescribeSizes()}"));
            });
        }

        // Close the pane that has the focus, with every tab in it, after 6 s
        // (after the drops of --demo-drop), as File > Close Pane does,
        // without the question.
        if (App.HasFlag("--demo-close"))
        {
            After(6, () =>
            {
                panes.ClosePane(panes.FocusedPane.Id);
                After(0.3, () => Log.Info($"close-pane: {panes.Describe()}"));
            });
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
    /// A drop without a mouse: lets a tab or a sidebar connection go at a
    /// point of the screen that lies on that part of a pane, and from there
    /// on everything is what a drag ends in (which pane and which part of it
    /// the point is on, whether the drop is taken, and where the tab goes).
    /// What it does not do is start a drag: the press and the first movement
    /// are a hand's.
    /// </summary>
    private void DemoDrop(string what, string paneText, string place)
    {
        var list = panes.Panes.ToList();
        if (!int.TryParse(paneText, out var paneNumber) || paneNumber < 1 || paneNumber > list.Count)
        {
            Log.Warn($"--demo-drop: there is no pane {paneText}");
            return;
        }
        var pane = list[paneNumber - 1];
        Point? point = place switch
        {
            "strip" => pane.TabBar.PointAtEnd(),
            "left" => pane.PointIn(DropZone.Left),
            "right" => pane.PointIn(DropZone.Right),
            "top" => pane.PointIn(DropZone.Top),
            "bottom" => pane.PointIn(DropZone.Bottom),
            "center" => pane.PointIn(DropZone.Center),
            _ => null,
        };
        string name;
        DragPayload payload;
        if (int.TryParse(what, out var tabNumber))
        {
            if (NumberedTab(tabNumber, "--demo-drop") is not { } found) return;
            name = $"tab {tabNumber} ({found.Tab.Title})";
            payload = new DragPayload { TabId = found.Tab.Id, Title = found.Tab.Title };
        }
        else if (model.FindConnection(what) is { } connection)
        {
            name = $"connection {connection.Name}";
            payload = new DragPayload { NodeIds = ["conn:" + connection.Id] };
        }
        else
        {
            Log.Warn($"--demo-drop: neither a tab's number nor a connection: {what}");
            return;
        }
        if (point is not { } at)
        {
            Log.Info($"drop: {name} on pane {paneNumber} ({place}): there is no such place on it; it stays where it is");
            return;
        }
        var taken = panes.DropAt(at, payload);
        // The layout has settled by then, and an emptied pane is gone.
        After(0.3, () => Log.Info($"drop: {name} on pane {paneNumber} ({place}): {(taken ? "taken" : "refused, it stays where it is")}; " +
                                  $"now {panes.Describe()}; panes {panes.DescribeSizes()}"));
    }

    /// <summary>A place on the screen (device pixels) that no window of the app covers: for letting a tab go there.</summary>
    private static Point PointOutsideEveryWindow()
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(all[0]);
        var area = SystemParameters.WorkArea;
        Point[] corners =
        [
            new(area.Right - 240, area.Bottom - 180), new(area.Left + 120, area.Bottom - 180),
            new(area.Right - 240, area.Top + 80), new(area.Left + 120, area.Top + 80),
        ];
        foreach (var corner in corners)
        {
            var screen = new Point(corner.X * dpi.DpiScaleX, corner.Y * dpi.DpiScaleY);
            if (DragController.IsOutsideEveryWindow(screen)) return screen;
        }
        // Every corner is covered: past the edge of the screen, then.
        return new Point((area.Right + 400) * dpi.DpiScaleX, (area.Top + 200) * dpi.DpiScaleY);
    }

    /// <summary>
    /// The check for reconnecting, without a mouse. Goes through every tab
    /// of every window and logs one <c>reconnect:</c> line for each: whether
    /// its session is running, over, or not to be reconnected now; what a
    /// right-click in the session comes to (its tab's menu with its items,
    /// or the session's own business; for a tab that is not showing, what it
    /// would come to once it is); and the items of the tab's menu, where one
    /// that is greyed out says so. Then it reconnects every session that can
    /// be, as the menu's Reconnect does, without the question a running
    /// shell is ended with.
    ///
    /// The right-click is not made: the line says what the pane decides
    /// about one (the same test the mouse handler makes), and no menu is put
    /// on screen.
    /// </summary>
    private static void DemoReconnect()
    {
        // Said for every tab first: reconnecting one shows it, which would
        // change what is said of the next.
        var tabs = all.ToList().SelectMany(window => window.NumberedTabs().Select(found => (Window: window, found.Pane, found.Tab))).ToList();
        foreach (var (window, pane, tab) in tabs)
        {
            var content = tab.Content;
            var state = content.IsLive ? "running" : content.AwaitsReconnect ? "over" : "not to be reconnected now";
            var menu = TabMenuPlan.Describe(window.TabMenuEntries(tab, pane));
            var rightClick = content.AwaitsReconnect ? $"the tab's menu {menu}" : "left to the session";
            var showing = ReferenceEquals(pane.SelectedTab, tab) ? "showing" : "behind another tab";
            Log.Info($"reconnect: {content.TabTitle}: {state}, {showing}; a right-click in it: {rightClick}; the tab's menu: {menu}");
        }
        foreach (var (window, _, tab) in tabs)
        {
            if (tab.Content.CanReconnect) window.Reconnect(tab, asking: false);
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
