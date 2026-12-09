using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Toolbox.Model;
using Toolbox.Terminal;
using Toolbox.Workspaces;

namespace Toolbox;

/// <summary>
/// One workspace: a window holding the connection sidebar and, beside it, a
/// layout of panes, each with tabs of its own. Every session is a tab. A new
/// one opens in the pane that has the focus; putting sessions side by side
/// is dragging a tab onto the edge of a pane. Another workspace is another
/// window, and the user's to ask for (File > New Workspace).
///
/// A tab taken out of every window (dragged out, or Move Tab to New Window)
/// is the same kind of window showing its session only: the title bar, the
/// tab, the session (<see cref="StandsAlone"/>).
/// </summary>
internal partial class MainWindow : Window, Sidebar.ISidebarHost
{
    private readonly AppModel model = AppModel.Shared;
    private readonly PaneContainer panes = new();
    private bool closingConfirmed;

    /// <summary>A workspace with one empty pane.</summary>
    public MainWindow() : this(null, standsAlone: false, null, null)
    {
    }

    /// <summary>
    /// A workspace with one empty pane, or one made of a tab that arrives
    /// with its session running (<paramref name="standsAlone"/>: as a window
    /// of that only, with <paramref name="sessions"/> the size its pane had
    /// and <paramref name="corner"/> where the window goes).
    /// </summary>
    private MainWindow(SessionTab? adopting, bool standsAlone, Size? sessions, Point? corner)
    {
        InitializeComponent();
        this.standsAlone = standsAlone;
        BuildThemeMenu();
        BindShortcuts();
        WorkspaceHost.Children.Add(panes);
        panes.LayoutChanged += Refresh;
        panes.ContentChanged += Refresh;
        panes.Emptied += WorkspaceEmptied;
        panes.OpenConnection = (connection, pane) => Open(connection, pane);
        panes.TabMenuProvider = (pane, tab) => TabMenu(tab, pane);
        panes.CloseTabRequested += (pane, tab) => CloseTab(tab, pane);
        panes.RenameTabRequested += RenameTab;
        panes.DetachTab = (tab, screen) => Detach(tab, screen);
        // One filter, two fields: the sidebar's own and the toolbar's.
        Sidebar.FilterChanged += text =>
        {
            if (SearchBox.Text != text) SearchBox.Text = text;
        };
        Sidebar.ExpandAllOnLoad = App.HasFlag("--expand-all");

        Register();
        if (standsAlone)
        {
            ApplyChrome();
            WindowStartupLocation = WindowStartupLocation.Manual;
            if (corner is { } at)
            {
                Left = at.X;
                Top = at.Y;
            }
            if (sessions is { } size) SizeToSessions(size);
        }
        else
        {
            sidebarShown = AppSettings.Shared.SidebarVisible;
            ApplyChrome();
        }
        if (adopting is not null) panes.FocusedPane.Add(adopting);
        Closing += OnClosing;
        Closed += OnClosed;
        Refresh();
    }

    internal PaneContainer Panes => panes;

    // ----- Tabs -----

    /// <summary>
    /// The tab an action is about and the pane it is in: an item of a tab's
    /// own menu names the tab, anything else means the tab showing in the
    /// pane that has the focus.
    /// </summary>
    private (PaneView Pane, SessionTab Tab)? Target(SessionTab? named = null)
    {
        if (named is not null) return panes.PaneHolding(named) is { } holder ? (holder, named) : null;
        var pane = panes.FocusedPane;
        return pane.SelectedTab is { } showing ? (pane, showing) : null;
    }

    /// <summary>Closes a tab, after a question when that interrupts something.</summary>
    internal void CloseTab(SessionTab tab, PaneView pane, bool asking = true)
    {
        if (asking && tab.Content.CloseWarning is { } warning && !Prompts.Confirm($"Close “{tab.Title}”?", warning, "Close"))
        {
            return;
        }
        pane.Close(tab);
    }

    /// <summary>
    /// File > Close Tab, the toolbar's button and the shortcut. On a pane
    /// with no tab among others it closes the pane.
    /// </summary>
    private void CloseFocusedTab()
    {
        if (Target() is { } target) CloseTab(target.Tab, target.Pane);
        else if (panes.PaneCount > 1) panes.ClosePane(panes.FocusedPane.Id);
    }

    /// <summary>File > Close Pane: the pane that has the focus, with every tab in it.</summary>
    private void CloseFocusedPane()
    {
        if (!CanClosePane) return;
        var pane = panes.FocusedPane;
        var warnings = pane.Tabs.Select(t => t.Content.CloseWarning).OfType<string>().ToList();
        if (warnings.Count > 0)
        {
            var message = warnings.Count == 1 ? warnings[0] : $"{warnings.Count} active sessions will be disconnected.";
            if (!Prompts.Confirm("Close pane?", message, "Close")) return;
        }
        panes.ClosePane(pane.Id);
    }

    /// <summary>
    /// Also reached by double-clicking the tab. An empty name goes back to
    /// naming the tab after its session.
    /// </summary>
    private void RenameTab(SessionTab tab)
    {
        var entered = Prompts.AskText(
            "Rename Tab",
            "Double-click a tab to rename it any time. Leave the name empty to have the tab named after its session.",
            tab.Title, "Rename");
        if (entered is null) return;
        var name = entered.Trim();
        // Confirming the automatic name unchanged does not pin it.
        if (tab.CustomName is null && name == tab.Title) return;
        tab.CustomName = name;
        panes.PaneHolding(tab)?.RefreshTabs();
    }

    /// <summary>
    /// Pane > Move Tab to New Pane on the Right, and Below, and the same in
    /// a tab's menu: what dragging the tab onto that edge of its pane does.
    /// </summary>
    private void MoveTabToNewPane(SessionTab? named, bool below)
    {
        if (Target(named) is not { } target) return;
        panes.DropTab(target.Tab.Id, target.Pane, PaneDrop.At(below ? DropZone.Bottom : DropZone.Right));
    }

    /// <summary>The menu of a tab: what a right-click on it brings up, and one anywhere in its session once that is over.</summary>
    internal IReadOnlyList<TabMenuEntry> TabMenuEntries(SessionTab tab, PaneView pane) =>
        TabMenuPlan.For(tab.Content.Connection is not null, tab.Content.CanReconnect, pane.Tabs.Count, standsAlone,
                        panes.Tabs.Count, OtherWholeWorkspaces.Select(w => w.WorkspaceName).ToList(), CanRejoinTabs);

    private ContextMenu TabMenu(SessionTab tab, PaneView pane)
    {
        var menu = new ContextMenu();
        foreach (var entry in TabMenuEntries(tab, pane))
        {
            switch (entry.Command)
            {
                case TabCommand.Reconnect:
                    menu.Items.Add(MenuEntry(entry, "TabMenuReconnect", () => Reconnect(tab)));
                    break;
                case TabCommand.Rename:
                    menu.Items.Add(MenuEntry(entry, "TabMenuRename", () => RenameTab(tab)));
                    break;
                case TabCommand.MoveToNewPaneRight:
                    menu.Items.Add(MenuEntry(entry, "TabMenuMoveRight", () => MoveTabToNewPane(tab, below: false)));
                    break;
                case TabCommand.MoveToNewPaneBelow:
                    menu.Items.Add(MenuEntry(entry, "TabMenuMoveBelow", () => MoveTabToNewPane(tab, below: true)));
                    break;
                case TabCommand.MoveToNewWindow:
                    menu.Items.Add(MenuEntry(entry, "TabMenuMoveToWindow", () => Detach(tab)));
                    break;
                case TabCommand.MoveToWorkspace:
                    var submenu = new MenuItem { Header = entry.Title };
                    foreach (var other in OtherWholeWorkspaces)
                    {
                        // An underscore in a name is not an access key.
                        submenu.Items.Add(MenuEntry(other.WorkspaceName.Replace("_", "__"), () => MoveTabToWorkspace(tab, other)));
                    }
                    menu.Items.Add(submenu);
                    break;
                case TabCommand.MoveWindowBackToTabs:
                    menu.Items.Add(MenuEntry(entry, "TabMenuBackToTabs", RejoinTabs));
                    break;
                case TabCommand.ShowSidebar:
                    menu.Items.Add(MenuEntry(entry, "TabMenuShowSidebar", MakeWhole));
                    break;
                case TabCommand.CloseTab:
                    menu.Items.Add(MenuEntry(entry, "TabMenuClose", () =>
                    {
                        if (panes.PaneHolding(tab) is { } holder) CloseTab(tab, holder);
                    }));
                    break;
                default:
                    menu.Items.Add(new Separator());
                    break;
            }
        }
        return menu;
    }

    private static MenuItem MenuEntry(TabMenuEntry entry, string automationId, Action handler)
    {
        var item = MenuEntry(entry.Title, handler);
        item.IsEnabled = entry.Enabled;
        AutomationProperties.SetAutomationId(item, automationId);
        return item;
    }

    private static MenuItem MenuEntry(string title, Action handler)
    {
        var item = new MenuItem { Header = title };
        item.Click += (_, _) => handler();
        return item;
    }

    /// <summary>
    /// The window's title, the toolbar, and whether this is still a window
    /// of one session only: after anything about the panes or their tabs
    /// changed.
    /// </summary>
    private void Refresh()
    {
        // More than one session is not a window of one session only (the
        // owner, on the Mac, 2026-12-04: "if multiple tabs are combined,
        // those should have the full app UI").
        if (standsAlone && panes.Tabs.Count > 1) MakeWhole();
        var title = panes.FocusedPane.SelectedTab?.Title;
        var wanted = title is null ? "Toolbox" : $"{title} - Toolbox";
        if (Title != wanted) Title = wanted;
        RefreshCommands();
        NoteTabs();
    }

    /// <summary>What this workspace is called in another's "Move to Workspace".</summary>
    private string WorkspaceName => panes.FocusedPane.SelectedTab?.Title ?? "Toolbox";

    // ----- What is possible right now -----

    /// <summary>Something to close: a tab, or an empty pane among others.</summary>
    private bool CanCloseTab => panes.FocusedPane.SelectedTab is not null || panes.PaneCount > 1;

    private bool CanClosePane => panes.PaneCount > 1 || panes.FocusedPane.Tabs.Count > 0;

    /// <summary>The connection behind the session showing in the focused pane, if any.</summary>
    private Connection? FocusedConnection => panes.FocusedPane.Content?.Connection;

    private bool CanBrowseFiles =>
        FocusedConnection is { } connection && (connection.Kind.UsesSsh() || connection.Kind.IsFileTransfer());

    /// <summary>The session showing in the focused pane if its text can be searched (a terminal).</summary>
    private ISearchablePane? FocusedSearchable => panes.FocusedPane.Content as ISearchablePane;

    private void RefreshCommands()
    {
        CloseTabButton.IsEnabled = CanCloseTab;
        BrowseFilesButton.IsEnabled = CanBrowseFiles;
    }

    private void OnMenuOpened(object sender, RoutedEventArgs e)
    {
        CloseTabItem.IsEnabled = CanCloseTab;
        ClosePaneItem.IsEnabled = CanClosePane;
        BrowseFilesItem.IsEnabled = CanBrowseFiles;
        var searchable = FocusedSearchable is not null;
        FindItem.IsEnabled = searchable;
        FindNextItem.IsEnabled = searchable;
        FindPreviousItem.IsEnabled = searchable;
        FocusNextItem.IsEnabled = panes.PaneCount > 1;
        FocusPreviousItem.IsEnabled = panes.PaneCount > 1;
        var pane = panes.FocusedPane;
        var showing = pane.SelectedTab;
        // Greyed out while the session is on its way up, and for a terminal on this PC.
        ReconnectItem.IsEnabled = showing is { Content.CanReconnect: true };
        // Not a pane's only tab: nothing would be left beside the new pane.
        MoveTabRightItem.IsEnabled = showing is not null && pane.Tabs.Count > 1;
        MoveTabBelowItem.IsEnabled = showing is not null && pane.Tabs.Count > 1;
        NextTabItem.IsEnabled = pane.Tabs.Count > 1;
        PreviousTabItem.IsEnabled = pane.Tabs.Count > 1;
        RenameTabItem.IsEnabled = showing is not null;
        MoveToWindowItem.IsEnabled = showing is not null && WorkspaceRules.CanDetach(standsAlone, panes.Tabs.Count);
        WindowsBackItem.IsEnabled = all.Any(w => w.standsAlone);

        // The profiles of the user's Windows Terminal, as its settings name them now.
        TerminalProfilesMenu.Items.Clear();
        foreach (var profile in WindowsTerminal.Profiles())
        {
            // An underscore in a name is not an access key.
            TerminalProfilesMenu.Items.Add(MenuEntry(profile.Name.Replace("_", "__"), () => OpenLocalTerminal(profile.Name)));
        }
        TerminalProfilesMenu.IsEnabled = TerminalProfilesMenu.Items.Count > 0;
        if (TerminalProfilesMenu.Items.Count == 0)
        {
            TerminalProfilesMenu.Items.Add(new MenuItem { Header = "No Profiles Found", IsEnabled = false });
        }

        foreach (var item in ThemeMenu.Items.OfType<MenuItem>())
        {
            item.IsChecked = (item.Tag as string) == ThemeStore.Shared.Current.Id;
        }
        LockVaultItem.IsEnabled = VaultManager.Shared.Vault.IsUnlocked();
        RequireAuthItem.IsChecked = VaultManager.Shared.RequiresAuthentication;
        RdpGraphicsItem.IsChecked = AppSettings.Shared.RdpFastGraphics;
        RdpClipboardItem.IsChecked = AppSettings.Shared.RdpShareClipboard;
        // A build that does not look for updates (one made for trying things) says so by greying both out.
        CheckUpdatesItem.IsEnabled = Updates.Shared.IsActive;
        AutoUpdatesItem.IsEnabled = Updates.Shared.IsActive;
        AutoUpdatesItem.IsChecked = Updates.Shared.IsActive && Updates.Shared.ChecksAutomatically;
    }

    // ----- Help > updates -----

    private async void OnCheckForUpdates(object sender, RoutedEventArgs e) => await Updates.Shared.CheckNowAsync();

    private void OnToggleAutomaticUpdates(object sender, RoutedEventArgs e) =>
        Updates.Shared.ChecksAutomatically = !Updates.Shared.ChecksAutomatically;

    // ----- View > Remote Desktop -----

    private void OnToggleRdpGraphics(object sender, RoutedEventArgs e)
    {
        AppSettings.Shared.RdpFastGraphics = !AppSettings.Shared.RdpFastGraphics;
        RemoteDesktopSwitched("Fast Graphics", AppSettings.Shared.RdpFastGraphics);
    }

    private void OnToggleRdpClipboard(object sender, RoutedEventArgs e)
    {
        AppSettings.Shared.RdpShareClipboard = !AppSettings.Shared.RdpShareClipboard;
        RemoteDesktopSwitched("Share Clipboard", AppSettings.Shared.RdpShareClipboard);
    }

    private void OnShowClipboardLog(object sender, RoutedEventArgs e) => Remote.ClipboardLog.Shared.Reveal();

    private static void RemoteDesktopSwitched(string name, bool on)
    {
        Log.Info($"remote desktop: {name} {(on ? "on" : "off")}");
        AppSettings.Shared.SaveSoon();
    }

    // ----- Menu and toolbar -----

    private void OnNewWorkspace(object sender, RoutedEventArgs e) => NewWorkspace();
    private void OnNewLocalTerminal(object sender, RoutedEventArgs e) => OpenLocalTerminal();
    private void OnNewConnection(object sender, RoutedEventArgs e) => EditConnection(null, null);
    private void OnNewCredential(object sender, RoutedEventArgs e) => EditCredential(null, null);
    private void OnNewProvider(object sender, RoutedEventArgs e) => EditProvider(null, null);
    private void OnBrowseFiles(object sender, RoutedEventArgs e) => BrowseFocused();
    private void OnReconnect(object sender, RoutedEventArgs e) => ReconnectFocused();
    private void OnMoveTabRight(object sender, RoutedEventArgs e) => MoveTabToNewPane(null, below: false);
    private void OnMoveTabBelow(object sender, RoutedEventArgs e) => MoveTabToNewPane(null, below: true);
    private void OnNextTab(object sender, RoutedEventArgs e) => panes.FocusedPane.SelectNeighbor(1);
    private void OnPreviousTab(object sender, RoutedEventArgs e) => panes.FocusedPane.SelectNeighbor(-1);
    private void OnMoveTabToWindow(object sender, RoutedEventArgs e) => DetachFocused();
    private void OnWindowsBackToTabs(object sender, RoutedEventArgs e) => BringWindowsBack();
    private void OnFind(object sender, RoutedEventArgs e) => FocusedSearchable?.Find();
    private void OnFindNext(object sender, RoutedEventArgs e) => FocusedSearchable?.FindNext();
    private void OnFindPrevious(object sender, RoutedEventArgs e) => FocusedSearchable?.FindPrevious();
    private void OnSyncProviders(object sender, RoutedEventArgs e) => SyncAllProviders();
    private void OnCloseTab(object sender, RoutedEventArgs e) => CloseFocusedTab();
    private void OnClosePane(object sender, RoutedEventArgs e) => CloseFocusedPane();
    private void OnCloseWorkspace(object sender, RoutedEventArgs e) => Close();
    private void OnExit(object sender, RoutedEventArgs e) => Quit();
    private void OnToggleSidebar(object sender, RoutedEventArgs e) => ToggleSidebar();
    private void OnSearchConnections(object sender, RoutedEventArgs e) => SearchConnections();
    private void OnTextBigger(object sender, RoutedEventArgs e) => ThemeStore.Shared.FontSize += 1;
    private void OnTextSmaller(object sender, RoutedEventArgs e) => ThemeStore.Shared.FontSize -= 1;
    private void OnTextReset(object sender, RoutedEventArgs e) => ThemeStore.Shared.FontSize = AppSettings.DefaultFontSize;
    private void OnSplitRight(object sender, RoutedEventArgs e) => panes.Split(SplitAxis.Horizontal);
    private void OnSplitDown(object sender, RoutedEventArgs e) => panes.Split(SplitAxis.Vertical);
    private void OnFocusNext(object sender, RoutedEventArgs e) => panes.FocusNeighbor(1);
    private void OnFocusPrevious(object sender, RoutedEventArgs e) => panes.FocusNeighbor(-1);
    private void OnRenameTab(object sender, RoutedEventArgs e) => RenameFocusedTab();
    private void OnLockVault(object sender, RoutedEventArgs e) => VaultManager.Shared.Lock();

    private void OnAbout(object sender, RoutedEventArgs e) =>
        Prompts.Info($"Toolbox {AppInfo.Display}",
                     $"SSH, RDP, VNC and file transfer sessions in one window.\n\ncore {CoreApi.CoreVersion()}");

    private async void OnToggleVaultAuth(object sender, RoutedEventArgs e)
    {
        try
        {
            await VaultManager.Shared.SetRequiresAuthenticationAsync(!VaultManager.Shared.RequiresAuthentication);
        }
        catch (VaultException error) when (error.IsCancellation)
        {
            // Left as it was.
        }
        catch (Exception error)
        {
            Prompts.Error("Couldn't change the vault setting", Errors.Describe(error));
        }
    }

    private void RenameFocusedTab()
    {
        if (Target() is { } target) RenameTab(target.Tab);
    }

    private void DetachFocused()
    {
        if (Target() is { } target) Detach(target.Tab);
    }

    private void ReconnectFocused()
    {
        if (Target() is { } target) Reconnect(target.Tab);
    }

    private void BrowseFocused()
    {
        if (CanBrowseFiles && FocusedConnection is { } connection) OpenFiles(connection);
    }

    private async void SyncAllProviders() => await ProviderSync.Shared.SyncAllAsync(automatic: false);

    private void BuildThemeMenu()
    {
        foreach (var theme in TerminalTheme.All)
        {
            // Checkable so the current theme shows its mark; the state is set each time the menu opens.
            var item = new MenuItem { Header = theme.Name, Tag = theme.Id, IsCheckable = true };
            item.Click += (_, _) => ThemeStore.Shared.Current = theme;
            ThemeMenu.Items.Add(item);
        }
    }

    /// <summary>
    /// App shortcuts, for a workspace window and for a window of its
    /// sessions only alike (which has no menu to find them in). They use
    /// Ctrl+Shift, Ctrl+Alt and Alt+Shift so that plain Ctrl+letter keys
    /// keep going to the terminal, where they are control characters. The
    /// Mac's ⌘ is Ctrl+Shift here, its ⌘⇧ Ctrl+Alt, and its ⌥⌘ Alt+Shift,
    /// where the pane actions are too.
    /// </summary>
    private void BindShortcuts()
    {
        const ModifierKeys ctrlShift = ModifierKeys.Control | ModifierKeys.Shift;
        const ModifierKeys altShift = ModifierKeys.Alt | ModifierKeys.Shift;
        const ModifierKeys ctrlAlt = ModifierKeys.Control | ModifierKeys.Alt;
        Shortcut(Key.N, altShift, () => NewWorkspace());
        Shortcut(Key.N, ctrlShift, () => EditConnection(null, null));
        Shortcut(Key.R, ctrlShift, SyncAllProviders);
        Shortcut(Key.B, ctrlShift, ToggleSidebar);
        Shortcut(Key.F, altShift, SearchConnections);
        Shortcut(Key.T, ctrlAlt, () => OpenLocalTerminal());
        Shortcut(Key.F, ctrlAlt, BrowseFocused);
        Shortcut(Key.F, ctrlShift, () => FocusedSearchable?.Find());
        Shortcut(Key.G, ctrlShift, () => FocusedSearchable?.FindNext());
        Shortcut(Key.G, ctrlAlt, () => FocusedSearchable?.FindPrevious());
        // Tabs: the ones of the pane that has the focus.
        Shortcut(Key.W, ctrlShift, CloseFocusedTab);
        Shortcut(Key.W, altShift, CloseFocusedPane);
        Shortcut(Key.W, ctrlAlt, Close);
        Shortcut(Key.Tab, ModifierKeys.Control, () => panes.FocusedPane.SelectNeighbor(1));
        Shortcut(Key.Tab, ctrlShift, () => panes.FocusedPane.SelectNeighbor(-1));
        Shortcut(Key.M, ctrlShift, () => MoveTabToNewPane(null, below: false));
        Shortcut(Key.R, ctrlAlt, RenameFocusedTab);
        Shortcut(Key.R, altShift, ReconnectFocused);
        // Panes.
        Shortcut(Key.OemPlus, altShift, () => panes.Split(SplitAxis.Horizontal));
        Shortcut(Key.OemMinus, altShift, () => panes.Split(SplitAxis.Vertical));
        Shortcut(Key.OemCloseBrackets, ctrlShift, () => panes.FocusNeighbor(1));
        Shortcut(Key.OemOpenBrackets, ctrlShift, () => panes.FocusNeighbor(-1));
        Shortcut(Key.OemPlus, ModifierKeys.Control, () => ThemeStore.Shared.FontSize += 1);
        Shortcut(Key.Add, ModifierKeys.Control, () => ThemeStore.Shared.FontSize += 1);
        Shortcut(Key.OemMinus, ModifierKeys.Control, () => ThemeStore.Shared.FontSize -= 1);
        Shortcut(Key.Subtract, ModifierKeys.Control, () => ThemeStore.Shared.FontSize -= 1);
        Shortcut(Key.D0, ModifierKeys.Control, () => ThemeStore.Shared.FontSize = AppSettings.DefaultFontSize);
        Shortcut(Key.NumPad0, ModifierKeys.Control, () => ThemeStore.Shared.FontSize = AppSettings.DefaultFontSize);
    }

    private void Shortcut(Key key, ModifierKeys modifiers, Action action) =>
        InputBindings.Add(new KeyBinding(new RelayCommand(action), key, modifiers));

    // ----- Search: the sidebar's filter, at the other end of the window -----

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        var text = SearchBox.Text;
        SearchHint.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (standsAlone) return;
        Sidebar.SetFilter(text);
        // What is searched for is found in the sidebar: it has to be there.
        if (text.Length > 0 && !sidebarShown) SetSidebarVisible(true);
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            // Return and the down arrow go on into the list of what was found.
            case Key.Enter or Key.Down:
                e.Handled = Sidebar.TakeKeyboardInList();
                break;
            case Key.Escape when SearchBox.Text.Length > 0:
                SearchBox.Clear();
                e.Handled = true;
                break;
        }
    }

    /// <summary>View > Search Connections: the keyboard into the toolbar's field.</summary>
    private void SearchConnections()
    {
        if (standsAlone) return;
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    // ----- Sidebar and window placement -----

    /// <summary>Whether this window shows its sidebar (a window of its sessions only never does).</summary>
    private bool sidebarShown = true;

    private bool sidebarAttached;

    /// <summary>
    /// View > Toggle Sidebar. A window of its session only has no sidebar to
    /// show by itself: the whole workspace comes back, sidebar open.
    /// </summary>
    private void ToggleSidebar()
    {
        if (standsAlone) MakeWhole();
        else SetSidebarVisible(!sidebarShown);
    }

    private void SetSidebarVisible(bool visible, bool remember = true)
    {
        sidebarShown = visible;
        if (visible)
        {
            // A window that was only its sessions gets its list when it is first asked for.
            if (!sidebarAttached)
            {
                sidebarAttached = true;
                Sidebar.Attach(this);
            }
            SidebarColumn.MinWidth = 220;
            SidebarColumn.Width = new GridLength(Math.Clamp(AppSettings.Shared.SidebarWidth, 220, 520));
            Sidebar.Visibility = Visibility.Visible;
            SidebarSplitter.Visibility = Visibility.Visible;
        }
        else
        {
            SidebarColumn.MinWidth = 0;
            SidebarColumn.Width = new GridLength(0);
            Sidebar.Visibility = Visibility.Collapsed;
            SidebarSplitter.Visibility = Visibility.Collapsed;
        }
        if (!remember) return;
        AppSettings.Shared.SidebarVisible = visible;
        AppSettings.Shared.SaveSoon();
    }

    private void OnSidebarResizing(object sender, DragStartedEventArgs e) => LiveResize.Begin();

    private void OnSidebarResized(object sender, DragCompletedEventArgs e)
    {
        LiveResize.End();
        AppSettings.Shared.SidebarWidth = SidebarColumn.ActualWidth;
        AppSettings.Shared.SaveSoon();
    }

    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;

    /// <summary>
    /// Dragging the window's edge resizes every pane step by step. Remote
    /// desktops wait for the end of the drag before asking for a new size.
    /// </summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource source) source.AddHook(WindowHook);
    }

    private static IntPtr WindowHook(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmEnterSizeMove) LiveResize.Begin();
        else if (message == WmExitSizeMove) LiveResize.End();
        return IntPtr.Zero;
    }

    /// <summary>Puts the window where it was when a workspace was last closed, if that is still on a screen.</summary>
    internal void RestorePlacement()
    {
        if (AppSettings.Shared.Window is not { } saved || saved.Width < 400 || saved.Height < 300) return;
        // Only if it still lands on a screen that exists.
        var visible = saved.Left + saved.Width > SystemParameters.VirtualScreenLeft + 80
                      && saved.Left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 80
                      && saved.Top >= SystemParameters.VirtualScreenTop - 10
                      && saved.Top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 80;
        if (!visible) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = saved.Left;
        Top = saved.Top;
        Width = saved.Width;
        Height = saved.Height;
        if (saved.Maximized) WindowState = WindowState.Maximized;
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!closingConfirmed && !quitting)
        {
            var busy = panes.SessionsToWarnAbout;
            // The last window there is closes the app with it.
            var last = all.Count == 1;
            if (busy > 0 && !Prompts.Confirm(last ? "Quit Toolbox?" : $"Close “{WorkspaceName}”?",
                                             $"{busy} active session{(busy == 1 ? "" : "s")} will be disconnected.",
                                             last ? "Quit" : "Close"))
            {
                e.Cancel = true;
                return;
            }
            closingConfirmed = true;
        }
        if (!standsAlone)
        {
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            AppSettings.Shared.Window = new WindowPlacement
            {
                Left = bounds.Left,
                Top = bounds.Top,
                Width = bounds.Width,
                Height = bounds.Height,
                Maximized = WindowState == WindowState.Maximized,
            };
        }
        panes.TerminateAll();
        // Local terminals are another program's windows: they get a moment to close.
        LocalTerminalPane.FinishAll(TimeSpan.FromSeconds(1.5));
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        panes.Dispose();
        Sidebar.Detach();
        Unregister();
    }
}

/// <summary>A command that just runs a delegate, for keyboard shortcuts.</summary>
internal sealed class RelayCommand(Action run, Func<bool>? canRun = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canRun?.Invoke() ?? true;

    public void Execute(object? parameter) => run();
}
