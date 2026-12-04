using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Toolbox.Workspaces;

namespace Toolbox.Files;

/// <summary>A file browser (SFTP, FTP or FTPS) living in a workspace pane.</summary>
internal partial class FileBrowserPane : UserControl, IPaneContent
{
    private readonly FileBrowserModel model;
    private bool terminated;
    /// <summary>On its way up: credentials are being found, or the connection made.</summary>
    private bool starting = true;

    public FileBrowserPane(Connection connection)
    {
        Connection = connection;
        model = new FileBrowserModel(connection);
        InitializeComponent();
        DataContext = model;
        Hint.Text = PaneText.ReconnectHint;
        model.ConnectedChanged += NoteState;
        model.PropertyChanged += OnModelChanged;
        PathBox.Text = model.Path;
        PreviewMouseDown += (_, _) => FocusRequested?.Invoke();
    }

    internal FileBrowserModel Model => model;

    // ----- IPaneContent -----

    public FrameworkElement View => this;
    /// <summary>The connection as it was saved when the session was last started.</summary>
    public Connection Connection { get; private set; }
    public string Title => $"Files · {Connection.Name}";
    public bool IsLive => model.IsConnected;

    /// <summary>
    /// Also while it is connected: a file session that has gone quiet shows
    /// it only when the next folder fails to load.
    /// </summary>
    public bool CanReconnect => !terminated && !starting;

    public string? ReconnectWarning =>
        model.Transfers.Any(t => t.IsRunning) ? "Transfers that are still running are stopped." : null;

    public event Action? TitleChanged;
    public event Action? StateChanged;
    public event Action? FocusRequested;
    public event Action<bool>? SessionEnded { add { } remove { } }

    public void FocusSession()
    {
        if (model.IsConnected) List.Focus();
        else Focus();
    }

    public void Terminate()
    {
        terminated = true;
        model.Disconnect();
    }

    /// <summary>Called again after <see cref="PrepareToReconnect"/>, like <see cref="StartFtp"/>.</summary>
    public async void Start(string username, SshAuth auth)
    {
        Starting(true);
        try { await model.ConnectAsync(username, auth); }
        finally { Starting(false); }
    }

    public async void StartFtp(string username, string password, bool secure)
    {
        Starting(true);
        try { await model.ConnectFtpAsync(username, password, secure); }
        finally { Starting(false); }
    }

    /// <summary>The user declined a prompt while resolving credentials.</summary>
    public void Cancelled()
    {
        model.Status = "Cancelled";
        Starting(false);
    }

    /// <summary>Credentials could not be resolved.</summary>
    public void Failed(string message)
    {
        model.Status = message;
        Starting(false);
    }

    /// <summary>
    /// Drops the session without closing the browser, so that
    /// <see cref="Start"/> or <see cref="StartFtp"/> can be called again as
    /// when the pane was opened. <paramref name="saved"/> is the connection
    /// as it is saved now.
    /// </summary>
    public void PrepareToReconnect(Connection saved)
    {
        if (terminated) return;
        var renamed = saved.Name != Connection.Name;
        Connection = saved;
        if (renamed) TitleChanged?.Invoke();
        // On its way up from here on, also while the model lets go of its session.
        starting = true;
        model.PrepareToReconnect(saved);
        NoteState();
    }

    private void Starting(bool value)
    {
        starting = value;
        NoteState();
    }

    /// <summary>
    /// Connected, over, or on its way up has changed. A browser that is not
    /// connected and can be says how: a right-click anywhere in its pane
    /// brings up the pane's menu.
    /// </summary>
    private void NoteState()
    {
        Hint.Visibility = ((IPaneContent)this).AwaitsReconnect ? Visibility.Visible : Visibility.Collapsed;
        StateChanged?.Invoke();
    }

    // ----- Events -----

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FileBrowserModel.Path)) PathBox.Text = model.Path;
    }

    private List<FileEntry> Selected => List.SelectedItems.OfType<FileEntry>().ToList();

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selected = Selected;
        DownloadButton.IsEnabled = selected.Any(s => !s.IsDir);
        DeleteButton.IsEnabled = selected.Count > 0;
    }

    private async void OnUp(object sender, RoutedEventArgs e) => await model.GoUpAsync();
    private async void OnHome(object sender, RoutedEventArgs e) => await model.GoHomeAsync();
    private async void OnRefresh(object sender, RoutedEventArgs e) => await model.RefreshAsync();
    private void OnUpload(object sender, RoutedEventArgs e) => model.Upload();
    private void OnDownload(object sender, RoutedEventArgs e) => model.Download(Selected);
    private async void OnNewFolder(object sender, RoutedEventArgs e) => await model.NewFolderAsync();
    private async void OnDelete(object sender, RoutedEventArgs e) => await model.DeleteAsync(Selected);
    private void OnClearFinished(object sender, RoutedEventArgs e) => model.ClearFinishedTransfers();

    private async void OnPathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await model.LoadAsync(PathBox.Text.Trim());
        PathBox.Text = model.Path;
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if ((e.OriginalSource as FrameworkElement)?.DataContext is FileEntry entry) model.Open(entry);
    }

    private async void OnListKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when List.SelectedItem is FileEntry entry:
                e.Handled = true;
                model.Open(entry);
                break;
            case Key.Delete:
                e.Handled = true;
                await model.DeleteAsync(Selected);
                break;
            case Key.Back:
                e.Handled = true;
                await model.GoUpAsync();
                break;
            case Key.F5:
                e.Handled = true;
                await model.RefreshAsync();
                break;
            case Key.F2 when List.SelectedItem is FileEntry renamed:
                e.Handled = true;
                await model.RenameAsync(renamed);
                break;
        }
    }

    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var picked = Selected;
        ListMenu.Items.Clear();
        if (picked.Count == 0)
        {
            ListMenu.Items.Add(Item("Upload…", model.Upload));
            ListMenu.Items.Add(Item("New Folder…", async () => await model.NewFolderAsync()));
            ListMenu.Items.Add(Item("Refresh", async () => await model.RefreshAsync()));
            return;
        }
        if (picked.Count == 1)
        {
            var entry = picked[0];
            ListMenu.Items.Add(entry.IsDir
                ? Item("Open", () => model.Open(entry))
                : Item("Download…", () => model.Download([entry])));
            ListMenu.Items.Add(Item("Rename…", async () => await model.RenameAsync(entry)));
            ListMenu.Items.Add(new Separator());
        }
        else if (picked.Any(p => !p.IsDir))
        {
            ListMenu.Items.Add(Item("Download…", () => model.Download(picked)));
            ListMenu.Items.Add(new Separator());
        }
        ListMenu.Items.Add(Item("Delete", async () => await model.DeleteAsync(picked)));
    }

    private static MenuItem Item(string title, Action handler)
    {
        var item = new MenuItem { Header = title };
        item.Click += (_, _) => handler();
        return item;
    }
}
