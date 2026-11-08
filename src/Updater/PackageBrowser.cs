using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SharedUpdater;

internal sealed class PackageBrowser : Form
{
    private readonly UpdateTransport transport;
    private readonly string suite;
    private readonly ListView packages = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        HideSelection = false,
        MultiSelect = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
        ShowItemToolTips = true,
        AccessibleName = "Available packages"
    };
    private readonly Button information = new() { Text = "Open &information page", AutoSize = true };
    private readonly Button download = new() { Text = "&Download…", AutoSize = true };
    private readonly Button install = new() { Text = "&Install…", AutoSize = true };
    private readonly Button cancel = new() { Text = "&Cancel download", AutoSize = true, Enabled = false };
    private readonly Label status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, UseMnemonic = false };
    private CancellationTokenSource? transfer;
    private bool closeAfterTransfer;
    private bool setupRunning;

    internal static void Show(AtomFeed feed, Artifact? upgrade, UpdateTransport transport,
        BrowserAnchor? anchor = null, string? track = null)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var browser = new PackageBrowser(feed, upgrade, transport, track);
        if (anchor is BrowserAnchor about)
        {
            BrowserPlacement.Attach(browser, about);
            browser.Load += (_, _) => browser.FitTitleColumn();
        }
        using var emphasis = upgrade is null ? null : new Font(browser.packages.Font, FontStyle.Bold);
        browser.AddPackages(feed, upgrade, emphasis);
        Application.Run(browser);
    }

    private PackageBrowser(AtomFeed feed, Artifact? upgrade, UpdateTransport transport, string? track)
    {
        this.transport = transport;
        suite = feed.Suite;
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

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true
        };
        actions.Controls.AddRange([information, download, install, cancel]);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = track is null ? 3 : 4,
            Padding = new Padding(10) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var row = 0;
        if (track is not null)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text = $"Following track {track}", AutoSize = true, UseMnemonic = false }, 0, row++);
        }
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        layout.Controls.Add(packages, 0, row++);
        layout.Controls.Add(actions, 0, row++);
        layout.Controls.Add(status, 0, row);
        Controls.Add(layout);

        status.Text = feed.Artifacts.Count == 0 ? "No packages are available." :
            upgrade is not null ? "An update is available. The upgrade is highlighted." :
            "Select a package to see its information page or download it.";
        packages.SelectedIndexChanged += (_, _) => UpdateButtons();
        information.Click += (_, _) => OpenInformationPage();
        download.Click += async (_, _) => await DownloadSelectedAsync(installAfterDownload: false);
        install.Click += async (_, _) => await DownloadSelectedAsync(installAfterDownload: true);
        cancel.Click += (_, _) => transfer?.Cancel();
        UpdateButtons();
    }

    private Artifact? SelectedArtifact =>
        packages.SelectedItems.Count == 1 ? (Artifact?)packages.SelectedItems[0].Tag : null;

    private void FitTitleColumn()
    {
        var title = packages.Columns[0];
        var version = packages.Columns[1];
        var available = packages.ClientSize.Width - version.Width - packages.DeviceDpi / 5;
        if (available >= packages.DeviceDpi && available < title.Width)
            title.Width = available;
    }

    private void AddPackages(AtomFeed feed, Artifact? upgrade, Font? emphasis)
    {
        ListViewItem? upgradeItem = null;
        packages.BeginUpdate();
        foreach (var artifact in feed.Artifacts)
        {
            var item = new ListViewItem(
                [artifact.Title, artifact.Version, artifact.Platform, string.Join(", ", artifact.Tracks), artifact.Package])
            {
                Tag = artifact,
                ToolTipText = artifact.Requirements.Count == 0 ? artifact.Title :
                    $"{artifact.Title}\r\nRequires {string.Join(", ", artifact.Requirements)}"
            };
            if (artifact.Id == upgrade?.Id && emphasis is not null)
            {
                item.Font = emphasis;
                upgradeItem = item;
            }
            packages.Items.Add(item);
        }
        packages.EndUpdate();

        var initial = upgradeItem ?? (packages.Items.Count > 0 ? packages.Items[0] : null);
        if (initial is not null)
        {
            Shown += (_, _) =>
            {
                initial.Selected = true;
                initial.Focused = true;
                initial.EnsureVisible();
                packages.Focus();
            };
        }
    }

    private void UpdateButtons()
    {
        bool ready = transfer is null && SelectedArtifact is not null;
        information.Enabled = ready;
        download.Enabled = ready;
        bool canInstall = SelectedArtifact is { } artifact && CanInstall(artifact);
        install.Visible = canInstall;
        install.Enabled = ready && canInstall;
        cancel.Enabled = transfer is not null && !setupRunning;
    }

    private bool CanInstall(Artifact artifact) => LauncherArchiveSignature.Available && LauncherInstaller.Supports(suite, artifact);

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
            (installAfterDownload && !CanInstall(artifact)))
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
        var work = Directory.CreateTempSubdirectory("Dlugosz-Updater-Install-");
        try
        {
            var archivePath = Path.Combine(work.FullName, "package.zip");
            await transport.DownloadAsync(artifact, archivePath, cancellationToken);
            status.Text = "Verifying the publisher and extracting Setup…";
            var payload = work.CreateSubdirectory("payload");
            using (var archive = File.Open(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await LauncherArchiveSignature.VerifyAsync(transport, artifact, archive, cancellationToken);
                await LauncherInstaller.ExtractAsync(archive, artifact, payload.FullName, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            setupRunning = true;
            UpdateButtons();
            status.Text = "Follow Launcher Setup to install the update.";
            await LauncherInstaller.RunAsync(payload.FullName, Handle);
            status.Text = "Launcher Setup closed.";
        }
        finally
        {
            try { work.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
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
