using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows.Forms;

namespace SharedUpdater;

internal sealed class PackageBrowser : Form
{
    private const string VersionIcon = "ⓘ";
    private readonly UpdateTransport transport;
    private readonly AtomFeed feed;
    private readonly SuiteRegistration? registration;
    private readonly string? runningUpdaterVersion = UpdatePolicy.RunningUpdaterVersion;
    private readonly Artifact? updaterUpgrade;
    private readonly Font upgradeFont;
    private string? track;
    private ImageList? rowImages;
    private readonly ListView packages = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        HideSelection = false,
        MultiSelect = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
        OwnerDraw = true,
        ShowItemToolTips = true,
        AccessibleName = "Available packages"
    };
    private readonly ComboBox tracks = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 100, DropDownWidth = 220, AccessibleName = "Update track"
    };
    private readonly Button information = new() { Text = "Open &information page", AutoSize = true };
    private readonly Button download = new() { Text = "&Download…", AutoSize = true };
    private readonly Button install = new() { Text = "&Install…", AutoSize = true };
    private readonly Button cancel = new() { Text = "&Cancel download", AutoSize = true, Enabled = false };
    private readonly Label status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, UseMnemonic = false };
    private CancellationTokenSource? transfer;
    private bool closeAfterTransfer;
    private bool setupRunning;
    private bool showUpdaterArtifacts;

    internal static void Show(AtomFeed feed, UpdateTransport transport, SuiteSettings settings, BrowserAnchor? anchor)
    {
        using var browser = new PackageBrowser(feed, transport, settings);
        if (anchor is BrowserAnchor about)
            BrowserPlacement.Attach(browser, about);
        browser.Load += (_, _) => browser.FitTitleColumn();
        Application.Run(browser);
    }

    private PackageBrowser(AtomFeed feed, UpdateTransport transport, SuiteSettings settings)
    {
        this.transport = transport;
        this.feed = feed;
        registration = settings.Registration;
        updaterUpgrade = UpdatePolicy.FindUpdaterUpgrade(feed, runningUpdaterVersion, UpdatePolicy.NativePlatform);
        track = settings.Track;
        upgradeFont = new Font(packages.Font, FontStyle.Bold);
        Text = $"Updates for {feed.Suite}";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(850, 440);
        MinimumSize = new Size(560, 300);

        packages.Columns.Add("Title", 295);
        packages.Columns.Add("Version", 95);
        packages.Columns.Add("Platform", 125);
        packages.Columns.Add("Track", 105);
        packages.Columns.Add("Package", 180);
        packages.DrawColumnHeader += (_, e) => DrawColumnHeader(e);
        packages.DrawItem += (_, e) => e.DrawDefault = true;
        packages.DrawSubItem += (_, e) => e.DrawDefault = true;

        var preferences = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        var installed = new Label
        {
            Text = registration is null ? "Installed version unavailable" : $"Installed version {registration.Version}",
            UseMnemonic = false, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 10, 0)
        };
        var trackLabel = new Label { Text = "&Track", AutoSize = true, Anchor = AnchorStyles.Left };
        var trackPreference = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left,
            WrapContents = false, Margin = Padding.Empty
        };
        tracks.Items.AddRange(UpdatePolicy.SelectableTracks(feed, registration, settings.KnownTracks, track));
        tracks.SelectedIndex = tracks.Items.IndexOf(track ?? UpdatePolicy.ReleaseTrack);
        tracks.SelectionChangeCommitted += (_, _) => ChangeTrack();
        trackPreference.Controls.AddRange([trackLabel, tracks]);
        preferences.Controls.AddRange([installed, trackPreference]);
        packages.HandleCreated += (_, _) => RefreshRowImages(preferences);
        packages.DpiChangedAfterParent += (_, _) => RefreshRowImages(preferences);
        var header = CreateHeader(preferences);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Margin = Padding.Empty
        };
        actions.Controls.AddRange([information, download, install, cancel]);
        var dismiss = new Button { Text = "&Dismiss", AutoSize = true, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        dismiss.Click += (_, _) => Close();
        CancelButton = dismiss;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4,
            Padding = new Padding(10) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(packages, 0, 1);
        layout.Controls.Add(actions, 0, 2);
        layout.Controls.Add(dismiss, 1, 2);
        layout.Controls.Add(status, 0, 3);
        layout.SetColumnSpan(header, 2);
        layout.SetColumnSpan(packages, 2);
        layout.SetColumnSpan(status, 2);
        Controls.Add(layout);

        packages.SelectedIndexChanged += (_, _) => UpdateButtons();
        information.Click += (_, _) => OpenInformationPage();
        download.Click += async (_, _) => await DownloadSelectedAsync(installAfterDownload: false);
        install.Click += async (_, _) => await DownloadSelectedAsync(installAfterDownload: true);
        cancel.Click += (_, _) => transfer?.Cancel();
        if (RefreshPackages() is { } initial)
        {
            Shown += (_, _) =>
            {
                SelectPackage(initial);
                packages.Focus();
            };
        }
        UpdateButtons();
    }

    private Artifact? SelectedArtifact =>
        packages.SelectedItems.Count == 1 ? (Artifact?)packages.SelectedItems[0].Tag : null;

    private TableLayoutPanel CreateHeader(FlowLayoutPanel preferences)
    {
        const string reveal = "Show Updater Client version and packages";
        var version = new Button
        {
            Text = VersionIcon, AccessibleName = reveal, FlatStyle = FlatStyle.Flat, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(26, 24),
            ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText : SystemColors.GrayText,
            Anchor = AnchorStyles.Right, UseMnemonic = false
        };
        version.FlatAppearance.BorderSize = 0;

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2, RowCount = 2, Margin = Padding.Empty
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        header.Controls.Add(preferences, 0, 0);
        header.Controls.Add(version, 1, 0);

        void FitVersion()
        {
            int preferred = preferences.GetPreferredSize(Size.Empty).Width + preferences.Margin.Horizontal +
                version.GetPreferredSize(Size.Empty).Width + version.Margin.Horizontal;
            bool wrap = showUpdaterArtifacts && preferred > header.ClientSize.Width;
            int row = wrap ? 1 : 0;
            if (header.GetRow(version) == row)
                return;

            header.SuspendLayout();
            header.SetColumnSpan(preferences, wrap ? 2 : 1);
            header.SetColumnSpan(version, wrap ? 2 : 1);
            header.SetCellPosition(version, new TableLayoutPanelCellPosition(wrap ? 0 : 1, row));
            header.ResumeLayout();
        }

        header.SizeChanged += (_, _) => FitVersion();
        version.Click += (_, _) =>
        {
            showUpdaterArtifacts = !showUpdaterArtifacts;
            version.Text = showUpdaterArtifacts ? $"Updater Client version {runningUpdaterVersion ?? "unavailable"}" : VersionIcon;
            version.AccessibleName = showUpdaterArtifacts ? version.Text : reveal;
            version.AccessibleDescription = showUpdaterArtifacts ? "Hide Updater Client version and packages." : null;
            FitVersion();
            if (RefreshPackages() is { } selected)
                SelectPackage(selected);
            UpdateButtons();
        };
        return header;
    }

    private int TitleInset => packages.DeviceDpi * 24 / 96;

    private void DrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
    {
        e.DrawBackground();
        int inset = e.ColumnIndex == 0 ? TitleInset : packages.DeviceDpi * 7 / 96;
        if (e.Bounds.Width <= inset)
            return;
        var text = Rectangle.FromLTRB(e.Bounds.Left + inset, e.Bounds.Top, e.Bounds.Right, e.Bounds.Bottom);
        TextRenderer.DrawText(e.Graphics, e.Header?.Text, e.Font, text,
            SystemInformation.HighContrast ? SystemColors.ControlText : SystemColors.GrayText,
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    private void RefreshRowImages(FlowLayoutPanel preferences)
    {
        preferences.Padding = new Padding(TitleInset - 2, 0, 0, 0);
        int size = packages.DeviceDpi * 16 / 96;
        var images = new ImageList { ImageSize = new Size(size, size), ColorDepth = ColorDepth.Depth32Bit };
        _ = images.Handle;
        using var icon = new Bitmap(size, size);
        images.Images.Add(icon);
        using (var graphics = Graphics.FromImage(icon))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.ScaleTransform(size / 16f, size / 16f);
            using var pen = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : Color.ForestGreen, 2)
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
            };
            graphics.DrawLines(pen, [new Point(3, 8), new Point(7, 12), new Point(13, 4)]);
        }
        images.Images.Add(icon);
        packages.SmallImageList = images;
        rowImages?.Dispose();
        rowImages = images;
    }

    private void FitTitleColumn()
    {
        var title = packages.Columns[0];
        var version = packages.Columns[1];
        var available = packages.ClientSize.Width - version.Width - packages.DeviceDpi / 5;
        if (available >= packages.DeviceDpi && available < title.Width)
            title.Width = available;
    }

    private ListViewItem? RefreshPackages()
    {
        var selection = SelectedArtifact;
        string platform = UpdatePolicy.NativePlatform;
        var installed = feed.Artifacts.Where(artifact => UpdatePolicy.IsInstalled(artifact, registration, platform))
            .OrderByDescending(artifact => artifact.Platform == platform).FirstOrDefault();
        ListViewItem? retainedSelection = null;
        ListViewItem? installedItem = null;
        packages.BeginUpdate();
        try
        {
            packages.Items.Clear();
            foreach (var artifact in feed.Artifacts)
            {
                if (!UpdatePolicy.IsVisibleInBrowser(artifact, showUpdaterArtifacts))
                    continue;
                bool isInstalled = artifact == installed;
                var item = new ListViewItem(
                    [artifact.Title, artifact.Version, artifact.Platform, string.Join(", ", artifact.Tracks), artifact.Package],
                    isInstalled ? 1 : 0)
                {
                    Tag = artifact,
                    ToolTipText = artifact.Title + (isInstalled ? "\r\nCurrently installed" : "") +
                        (artifact.Requirements.Count == 0 ? "" : $"\r\nRequires {string.Join(", ", artifact.Requirements)}")
                };
                packages.Items.Add(item);
                if (isInstalled)
                    installedItem = item;
                if (artifact == selection)
                    retainedSelection = item;
            }
        }
        finally
        {
            packages.EndUpdate();
        }

        var upgrade = MarkUpdateChoices();
        return retainedSelection ?? upgrade ?? installedItem ?? (packages.Items.Count == 0 ? null : packages.Items[0]);
    }

    private static void SelectPackage(ListViewItem item)
    {
        item.Selected = true;
        item.Focused = true;
        item.EnsureVisible();
    }

    private ListViewItem? MarkUpdateChoices()
    {
        var upgrade = UpdatePolicy.FindUpgrade(feed, registration, UpdatePolicy.NativePlatform, track);
        ListViewItem? applicationChoice = null;
        ListViewItem? updaterChoice = null;
        foreach (ListViewItem item in packages.Items)
        {
            var id = ((Artifact)item.Tag!).Id;
            bool applicationUpdate = id == upgrade?.Id;
            bool updaterUpdate = id == updaterUpgrade?.Id;
            item.Font = applicationUpdate || updaterUpdate ? upgradeFont : packages.Font;
            if (applicationUpdate)
                applicationChoice = item;
            if (updaterUpdate)
                updaterChoice = item;
        }
        var chosen = applicationChoice ?? updaterChoice;
        if (transfer is null)
        {
            status.Text = packages.Items.Count == 0 ? "No packages are available." :
                chosen is not null ? "Available updates are in bold." :
                tracks.SelectedIndex < 0 && tracks.Items.Count > 0 ? "Choose a track to enable automatic application updates." :
                "Select a package to see its information page or download it.";
        }
        return chosen;
    }

    private void ChangeTrack()
    {
        if (tracks.SelectedItem is not string selection || selection == track)
            return;
        try
        {
            WindowsSettings.RecordTrack(feed.Suite, selection);
            track = selection;
            MarkUpdateChoices();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            tracks.SelectedIndex = tracks.Items.IndexOf(track ?? UpdatePolicy.ReleaseTrack);
            status.Text = "Couldn’t save the update track. The previous track is still selected.";
        }
    }

    private void UpdateButtons()
    {
        bool ready = transfer is null && SelectedArtifact is not null;
        information.Enabled = ready;
        download.Enabled = ready;
        bool canInstall = SelectedArtifact is { } artifact && LauncherInstaller.CanInstall(feed.Suite, artifact);
        install.Visible = canInstall;
        install.Enabled = ready && canInstall;
        cancel.Enabled = transfer is not null && !setupRunning;
        tracks.Enabled = transfer is null && tracks.Items.Count > 0;
    }

    private void OpenInformationPage()
    {
        if (SelectedArtifact is not { } artifact)
            return;
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(artifact.InformationUri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            status.Text = "Windows couldn’t open the information page.";
        }
    }

    private string? ChooseDownloadPath(Artifact artifact)
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Save verified download",
            InitialDirectory = DownloadsFolder(),
            FileName = SuggestedFileName(artifact),
            AddExtension = false,
            OverwritePrompt = false
        };
        dialog.FileOk += (_, args) =>
        {
            if (!File.Exists(dialog.FileName))
                return;
            args.Cancel = true;
            MessageBox.Show(dialog.FileName + " already exists. Choose a different filename.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    }

    private async Task DownloadSelectedAsync(bool installAfterDownload)
    {
        if (transfer is not null || SelectedArtifact is not { } artifact ||
            (installAfterDownload && !LauncherInstaller.CanInstall(feed.Suite, artifact)))
            return;

        var destination = installAfterDownload ? null : ChooseDownloadPath(artifact);
        if (!installAfterDownload && destination is null)
            return;

        using var cancellation = new CancellationTokenSource();
        transfer = cancellation;
        UpdateButtons();
        cancel.Focus();
        status.Text = $"Downloading and verifying {artifact.Title}…";
        try
        {
            if (destination is not null)
            {
                await transport.DownloadAsync(artifact, destination, cancellation.Token);
                status.Text = $"Verified and saved {Path.GetFileName(destination)}.";
            }
            else
            {
                await InstallPackageAsync(artifact, cancellation.Token);
            }
        }
        catch (OperationCanceledException)
        {
            status.Text = cancellation.IsCancellationRequested ? "Download canceled." : "The download timed out.";
        }
        catch (UpdateException error)
        {
            status.Text = error.Message;
        }
        catch (InvalidDataException)
        {
            status.Text = "The installer archive couldn’t be opened safely.";
        }
        catch (Win32Exception error)
        {
            status.Text = error.NativeErrorCode == 1223 ? "Setup canceled." : "Windows couldn’t start Setup.";
        }
        catch (IOException)
        {
            status.Text = installAfterDownload ? "Couldn’t prepare Setup. Check the temporary folder and try again." :
                "The download couldn’t be saved. Check the destination and try again.";
        }
        catch (UnauthorizedAccessException)
        {
            status.Text = "Windows denied access to the destination. Choose a different folder.";
        }
        finally
        {
            transfer = null;
            setupRunning = false;
            UpdateButtons();
            if (closeAfterTransfer)
                Close();
        }
    }

    private async Task InstallPackageAsync(Artifact artifact, CancellationToken cancellationToken)
    {
        using var setup = await LauncherInstaller.PrepareAsync(transport, artifact, cancellationToken,
            () => status.Text = "Verifying the publisher and extracting Setup…");
        cancellationToken.ThrowIfCancellationRequested();
        setupRunning = true;
        UpdateButtons();
        status.Text = "Follow Launcher Setup to install the update.";
        await setup.RunAsync(Handle);
        status.Text = "Launcher Setup closed.";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (transfer is not null)
        {
            e.Cancel = true;
            closeAfterTransfer = true;
            transfer.Cancel();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            rowImages?.Dispose();
            upgradeFont.Dispose();
        }
    }

    private static string SuggestedFileName(Artifact artifact)
    {
        string name = Uri.UnescapeDataString(artifact.DownloadUri.Segments[^1]);
        return string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            ? "download"
            : name;
    }

    private static string DownloadsFolder()
    {
        var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        int result = SHGetKnownFolderPath(in downloads, 0, IntPtr.Zero, out var path);
        try
        {
            return result == 0 ? Marshal.PtrToStringUni(path) ?? "" : "";
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
        }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(in Guid folder, uint flags, IntPtr token, out IntPtr path);
}
