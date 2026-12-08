// Shared Updater Client (Catalog) - src/Updater/PackageBrowser.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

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
    private const string HelpUrl = "https://updates.dlugosz.enterprises/downloads/shared-updater/help/";
    private const int RowTipDuration = 30_000;
    private const int DefaultDpi = 96;
    private static readonly Size DefaultClientSize = new(850, 440);
    private enum RowMarker { None, Installed, Older, Downloaded }

    private readonly UpdateTransport transport;
    private readonly AtomFeed feed;
    private readonly SuiteRegistration? registration;
    private readonly InstallScope? applicationScope;
    private readonly BrowserAnchor? anchor;
    private readonly DownloadHistory history;
    private readonly bool historyReadFailed;
    private readonly string? runningUpdaterVersion = UpdatePolicy.RunningUpdaterVersion;
    private readonly Artifact? updaterUpgrade;
    private readonly Font upgradeFont;
    private readonly Icon catalogIcon = new(typeof(PackageBrowser), "updater.ico");
    private string? track;
    private uint cadenceDays;
    private ImageList? rowImages;
    private readonly string? installedArtworkExecutable;
    private Icon? installedVersionIcon;
    private Font? recommendedRowFont;
    private int columnDpi = DefaultDpi;
    private ListViewItem? hoveredRow;
    private readonly ListView packages = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        HideSelection = false,
        MultiSelect = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
        OwnerDraw = true,
        AccessibleName = "Available packages"
    };
    private readonly ComboBox tracks = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 100, DropDownWidth = 220, AccessibleName = "Update track"
    };
    private readonly CadenceInput cadence = new()
    {
        Width = 64, Maximum = uint.MaxValue, AccessibleName = "Days between automatic checks",
        AccessibleDescription = "Enter zero to turn off automatic checks."
    };
    private readonly Label cadenceCaption = new() { Text = "Check &every", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly ToolTip toolTip = new() { ShowAlways = true };
    private readonly System.Windows.Forms.Timer rowTipDelay = new() { Interval = 450 };
    private readonly CatalogButton information = new("Information &page", CatalogButton.Symbol.Web);
    private readonly CatalogButton download = new("&Download…", CatalogButton.Symbol.Download);
    private readonly CatalogButton install = new("&Install…", CatalogButton.Symbol.Bolt, CatalogButton.Accent.Install, bold: true);
    private readonly CatalogButton skipBuild = new("S&kip build");
    private readonly PackageStatusLabel status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, UseMnemonic = false };
    private readonly (LauncherUpdateReceipt Receipt, Artifact Current, Artifact Previous)? archiveRestore;
    private CancellationTokenSource? transfer;
    private bool closeAfterTransfer;
    private bool updaterHandoffAccepted;
    private LauncherUpdateReceipt? setupReview;
    private LauncherStartupPlan? startupPlan;
    private bool setupRunning;
    private bool showUpdaterArtifacts;
    private LauncherSkipSnapshot? skips;
    private readonly SuiteIdentity requestingSuite;
    private readonly bool updaterOnly;
    private readonly Label? maintainerNotice;

    internal readonly record struct Outcome(bool UpdaterHandoffAccepted, LauncherUpdateReceipt? SetupReview, LauncherStartupPlan? StartupPlan);

    internal static Outcome Show(SuiteIdentity requestingSuite, AtomFeed feed, UpdateTransport transport, SuiteSettings? settings, BrowserAnchor? anchor,
        InstallScope? applicationScope = null, bool showUpdaterArtifacts = false, PackageStatus? resumeNotice = null,
        LauncherSkipSnapshot? skips = null, LauncherRevertTarget? revertTarget = null, string? maintainerMessage = null)
    {
        using var browser = new PackageBrowser(requestingSuite, feed, transport, settings, anchor, applicationScope,
            showUpdaterArtifacts, resumeNotice, skips, revertTarget, maintainerMessage);
        BrowserPlacement.Attach(browser, anchor);
        browser.Load += (_, _) => browser.FitTitleColumn();
        Application.Run(browser);
        return new(browser.updaterHandoffAccepted, browser.setupReview, browser.startupPlan);
    }

    internal static void ShowMaintainer(SuiteIdentity requestingSuite, AtomFeed feed, UpdateTransport transport, string message,
        BrowserAnchor? anchor, InstallScope? scope, PackageStatus? resumeNotice)
    {
        Show(requestingSuite, feed, transport, null, anchor, scope, showUpdaterArtifacts: true,
            resumeNotice: resumeNotice, maintainerMessage: message);
    }

    private PackageBrowser(SuiteIdentity requestingSuite, AtomFeed feed, UpdateTransport transport, SuiteSettings? settings, BrowserAnchor? anchor = null,
        InstallScope? applicationScope = null, bool showUpdaterArtifacts = false, PackageStatus? resumeNotice = null,
        LauncherSkipSnapshot? skips = null, LauncherRevertTarget? revertTarget = null, string? maintainerMessage = null)
    {
        SuspendLayout();
        this.transport = transport;
        this.feed = feed;
        this.requestingSuite = requestingSuite;
        updaterOnly = maintainerMessage is not null;
        registration = settings?.Registration;
        this.applicationScope = applicationScope;
        this.anchor = anchor;
        if (!updaterOnly)
            installedArtworkExecutable = registration?.ArtworkExecutable ??
                (anchor is { } owner ? BrowserPlacement.ReadAnchorExecutable(owner) : null);
        this.showUpdaterArtifacts = showUpdaterArtifacts;
        this.skips = skips;
        history = DownloadHistory.Load(out historyReadFailed);
        updaterUpgrade = UpdatePolicy.FindUpdaterUpgrade(feed, runningUpdaterVersion, UpdatePolicy.NativePlatform);
        track = settings?.Track;
        upgradeFont = new Font(packages.Font, FontStyle.Bold);
        Text = updaterOnly ? UpdaterWindowTitle.Default : UpdaterWindowTitle.ForFeed(feed);
        Icon = catalogIcon;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = DefaultClientSize;
        MinimumSize = new Size(560, 350);

        packages.Columns.Add("Title", 235);
        packages.Columns.Add("Version", 85);
        packages.Columns.Add("Platform", 112);
        packages.Columns.Add("Track", 125);
        packages.Columns.Add("Status", 158);
        packages.DrawColumnHeader += (_, e) => DrawColumnHeader(e);
        packages.DrawItem += (_, e) => e.DrawDefault = true;
        packages.DrawSubItem += (_, e) => e.DrawDefault = true;
        packages.MouseMove += (_, e) => SetHoveredRow(RowAt(e.Location));
        packages.MouseLeave += (_, _) => SetHoveredRow(null);
        packages.MouseWheel += (_, _) => SetHoveredRow(null);
        packages.MouseDown += (_, _) => SetHoveredRow(null);
        Deactivate += (_, _) => SetHoveredRow(null);
        rowTipDelay.Tick += (_, _) => ShowRowTip();

        var preferences = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty
        };
        var installed = new Label
        {
            Text = registration is null ? "Installed version unavailable" : $"Installed version {registration.Version}",
            UseMnemonic = false, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 10, 0),
            TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent
        };
        var trackLabel = new Label { Text = "Follow &track", AutoSize = true, Anchor = AnchorStyles.Left };
        var trackPreference = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left,
            WrapContents = false, Margin = Padding.Empty
        };
        tracks.Items.AddRange(UpdatePolicy.SelectableTracks(feed, registration, settings?.KnownTracks ?? [], track));
        tracks.SelectedIndex = tracks.Items.IndexOf(track ?? UpdatePolicy.ReleaseTrack);
        tracks.SelectionChangeCommitted += (_, _) => ChangeTrack();
        trackPreference.Controls.AddRange([trackLabel, tracks]);
        var cadencePreference = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left,
            WrapContents = false, Margin = new Padding(8, 0, 0, 0)
        };
        var daysLabel = new Label { Text = "days", AutoSize = true, Anchor = AnchorStyles.Left };
        cadence.Anchor = AnchorStyles.Left;
        DisplayCadence(settings?.CadenceDays ?? 0);
        cadence.ValueChanged += (_, _) => ChangeCadence();
        cadencePreference.Controls.AddRange([cadenceCaption, cadence, daysLabel]);
        if (maintainerMessage is not null)
        {
            maintainerNotice = new Label { Text = maintainerMessage, UseMnemonic = false, AutoSize = true,
                Margin = new Padding(0, 4, 8, 4), Anchor = AnchorStyles.Left };
            preferences.Controls.Add(maintainerNotice);
        }
        else
        {
            preferences.Controls.AddRange([installed, trackPreference, cadencePreference]);
        }
        // Paint in the existing gutter so the icon never sets the flow panel's row height.
        preferences.Paint += (_, e) =>
        {
            if (installedVersionIcon is not { } icon || installed.Parent != preferences)
                return;

            int rowBottom = trackPreference.Top >= installed.Bottom ? trackPreference.Top : preferences.ClientSize.Height;
            int size = Math.Min(icon.Width, rowBottom);
            if (size <= 0)
                return;

            int left = installed.Left + (installed.Padding.Left - size) / 2;
            int top = Math.Clamp(installed.Top + (installed.Height - size) / 2, 0, rowBottom - size);
            e.Graphics.DrawIcon(icon, new Rectangle(left, top, size, size));
        };
        preferences.Layout += (_, _) => preferences.Invalidate();
        packages.HandleCreated += (_, _) => RefreshPackageMetrics(preferences, installed);
        packages.DpiChangedAfterParent += (_, _) => RefreshPackageMetrics(preferences, installed);
        var headerRow = new RowStyle(SizeType.Absolute, cadence.Height + cadence.Margin.Vertical);
        var header = CreateHeader(preferences, headerRow);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            Margin = Padding.Empty
        };
        actions.Controls.AddRange([information, download, install, skipBuild]);
        var dismiss = new CatalogButton("&Dismiss", CatalogButton.Symbol.Close);
        dismiss.Click += (_, _) => Close();
        CancelButton = dismiss;
        var help = new CatalogButton("", CatalogButton.Symbol.Help, CatalogButton.Accent.Help)
        {
            AccessibleName = "Help",
            AccessibleDescription = "Opens Shared Updater Client help in your browser."
        };
        help.Click += (_, _) => OpenBrowserPage(HelpUrl, "Windows couldn’t open the Updater help page.");
        toolTip.SetToolTip(help, "Shared Updater Client help");
        var windowActions = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            Margin = Padding.Empty, Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        windowActions.Controls.AddRange([dismiss, help]);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4,
            Padding = new Padding(10) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(headerRow);
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(packages, 0, 1);
        layout.Controls.Add(actions, 0, 2);
        layout.Controls.Add(windowActions, 1, 2);
        layout.Controls.Add(status, 0, 3);
        layout.SetColumnSpan(header, 2);
        layout.SetColumnSpan(packages, 2);
        layout.SetColumnSpan(status, 2);
        Controls.Add(layout);

        packages.SelectedIndexChanged += (_, _) => UpdateButtons();
        information.Click += (_, _) => OpenInformationPage();
        download.Click += async (_, _) => await DownloadOrCancelAsync();
        install.Click += async (_, _) => await DownloadSelectedAsync(installAfterDownload: true);
        skipBuild.Click += (_, _) => ChangeBuildSkip();
        var (revert, ambiguous) = revertTarget is null ? (null, false) :
            FindRevertArtifact(feed, registration, revertTarget.Version, revertTarget.Archive);
        if (revert is not null && !ProductInstaller.CanInstall(feed.Suite, revert, applicationScope))
            revert = null;
        if (revert is not null && revertTarget?.Receipt is { } receipt && applicationScope == receipt.Target.Scope &&
            !IsSkipped(revert) && LauncherArchiveRestore.CanRestore(receipt) &&
            LauncherArchiveRestore.FindPair(feed, receipt) is { } pair && ReferenceEquals(pair.Previous, revert))
            archiveRestore = (receipt, pair.Current, revert);
        var initial = RefreshPackages(revert);
        if (initial is not null && (revertTarget is null || revert is not null))
        {
            Shown += (_, _) =>
            {
                SelectPackage(initial, revealUpdater: showUpdaterArtifacts && revertTarget is null);
                packages.Focus();
            };
        }
        if (revertTarget is not null)
        {
            if (archiveRestore is not null)
                status.Set($"Choose Revert… to restore Launcher {revert!.Version} from its verified package.");
            else if (revert is not null)
                status.Set($"Choose Install… to open Setup for Launcher {revert.Version}.");
            else
                status.Set(revertTarget.Archive is not null ? $"The previously installed Launcher {revertTarget.Version} archive is unavailable." :
                    ambiguous ? $"Several packages offer Launcher {revertTarget.Version}. Check their details before installing." :
                    $"No installable Launcher {revertTarget.Version} package is available for this installation.", PackageStatusKind.Error);
        }
        else if (resumeNotice is not null)
            status.Set(resumeNotice.Text, resumeNotice.Kind);
        UpdateButtons();
        AutoScaleDimensions = new SizeF(DefaultDpi, DefaultDpi);
        ResumeLayout(performLayout: true);
    }

    protected override void OnLoad(EventArgs e)
    {
        // The window frame now uses the opening monitor's DPI. Set the client
        // size before the Load handlers fit the window beside Launcher's About box.
        ClientSize = LogicalToDeviceUnits(DefaultClientSize);
        base.OnLoad(e);
    }

    internal static (Artifact? Artifact, bool Ambiguous) FindRevertArtifact(AtomFeed feed, SuiteRegistration? registration,
        string version, LauncherArchiveIdentity? exact = null)
    {
        if (feed.Suite != "launcher" || registration is not { Package: "launcher" } ||
            !UpdatePolicy.TryReadNumericVersion(version, out var previous) ||
            !UpdatePolicy.TryReadNumericVersion(registration.Version, out var current) || previous == current)
            return (null, false);

        var matches = feed.Artifacts.Where(artifact => ProductInstaller.Supports(feed.Suite, artifact) &&
            (exact is null || exact.IsValid && exact.Matches(artifact)) &&
            UpdatePolicy.TryReadNumericVersion(artifact.Version, out var offered) && offered == previous).Take(2).ToArray();
        return matches.Length == 1 ? (matches[0], false) : (null, matches.Length > 1);
    }

    private Artifact? SelectedArtifact =>
        packages.SelectedItems.Count == 1 ? (Artifact?)packages.SelectedItems[0].Tag : null;

    private bool CanRestore(Artifact artifact) => archiveRestore is { } restore &&
        ReferenceEquals(restore.Previous, artifact) && !IsSkipped(artifact);

    private TableLayoutPanel CreateHeader(FlowLayoutPanel preferences, RowStyle headerRow)
    {
        const string reveal = "Show Updater Client version and packages";
        var version = new Button
        {
            Text = VersionIcon, AccessibleName = reveal, FlatStyle = FlatStyle.Flat, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(26, 24),
            ForeColor = SystemInformation.HighContrast ? SystemColors.ControlText : SystemColors.GrayText,
            Anchor = AnchorStyles.Top | AnchorStyles.Right, UseMnemonic = false
        };
        version.FlatAppearance.BorderSize = 0;
        var updateNotice = new LinkLabel
        {
            Text = "Updater Client update available", AutoSize = true, Anchor = AnchorStyles.Left, Font = upgradeFont
        };

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3, RowCount = 1, Margin = Padding.Empty
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        header.Controls.Add(preferences, 0, 0);
        header.Controls.Add(updateNotice, 1, 0);
        header.Controls.Add(version, 2, 0);

        void FitHeader()
        {
            if (header.IsDisposed)
                return;
            var button = version.GetPreferredSize(Size.Empty) + version.Margin.Size;
            var notice = updateNotice.Visible ? updateNotice.GetPreferredSize(Size.Empty) + updateNotice.Margin.Size : Size.Empty;
            int available = Math.Max(1, header.ClientSize.Width - button.Width - notice.Width);
            if (maintainerNotice is not null)
                maintainerNotice.MaximumSize = new Size(Math.Max(1, available - maintainerNotice.Margin.Horizontal), 0);
            var left = preferences.GetPreferredSize(new Size(available, 0));
            int height = Math.Max(left.Height, Math.Max(button.Height, notice.Height));
            if (headerRow.Height != height)
                headerRow.Height = height;
        }

        void QueueHeaderFit()
        {
            // The parent table must finish assigning the new width before measuring wrapped controls.
            if (header.IsHandleCreated)
                header.BeginInvoke(FitHeader);
        }

        void UpdateVersionButton()
        {
            const string hide = "Hide Updater Client version and packages";
            updateNotice.Visible = !showUpdaterArtifacts && updaterUpgrade is not null;
            cadenceCaption.Visible = !showUpdaterArtifacts;
            version.Text = showUpdaterArtifacts ? $"Updater Client version {runningUpdaterVersion ?? "unavailable"}" : VersionIcon;
            version.AccessibleName = showUpdaterArtifacts ? version.Text : reveal;
            version.AccessibleDescription = showUpdaterArtifacts ? hide : null;
            toolTip.SetToolTip(version, showUpdaterArtifacts ? hide : reveal);
        }

        void ShowUpdaterPackages(bool show, Artifact? preferred = null)
        {
            showUpdaterArtifacts = show;
            UpdateVersionButton();
            QueueHeaderFit();
            if (RefreshPackages(preferred) is { } selected)
                SelectPackage(selected, revealUpdater: show);
            if (preferred is not null)
                packages.Focus();
            UpdateButtons();
        }

        UpdateVersionButton();
        header.HandleCreated += (_, _) => QueueHeaderFit();
        header.SizeChanged += (_, _) => QueueHeaderFit();
        header.DpiChangedAfterParent += (_, _) => QueueHeaderFit();
        preferences.PaddingChanged += (_, _) => QueueHeaderFit();
        if (updaterOnly)
            version.Enabled = false;
        else
            version.Click += (_, _) => ShowUpdaterPackages(!showUpdaterArtifacts);
        updateNotice.LinkClicked += (_, _) => ShowUpdaterPackages(true, updaterUpgrade);
        return header;
    }

    private int TitleInset => packages.LogicalToDeviceUnits(24);

    private void DrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
    {
        e.DrawBackground();
        int inset = e.ColumnIndex == 0 ? TitleInset : packages.LogicalToDeviceUnits(7);
        if (e.Bounds.Width <= inset)
            return;
        var text = Rectangle.FromLTRB(e.Bounds.Left + inset, e.Bounds.Top, e.Bounds.Right, e.Bounds.Bottom);
        TextRenderer.DrawText(e.Graphics, e.Header?.Text, e.Font, text,
            SystemInformation.HighContrast ? SystemColors.ControlText : SystemColors.GrayText,
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    private void RefreshPackageMetrics(FlowLayoutPanel preferences, Label installed)
    {
        SetHoveredRow(null);
        int titlePadding = packages.LogicalToDeviceUnits(22);
        installedVersionIcon?.Dispose();
        installedVersionIcon = ReadInstalledVersionIcon(packages.LogicalToDeviceUnits(20));
        installed.Padding = new Padding(installedVersionIcon is null ? 0 : titlePadding, 0, 0, 0);
        preferences.Padding = new Padding(installedVersionIcon is null ? titlePadding : 0, 0, 0, 0);
        preferences.Invalidate();
        installed.Invalidate();
        tracks.DropDownWidth = packages.LogicalToDeviceUnits(220);

        int dpi = packages.DeviceDpi;
        if (columnDpi != dpi)
        {
            // The ListView stores its header widths in pixels, including widths the user resized.
            foreach (ColumnHeader column in packages.Columns)
                column.Width = (int)Math.Round(column.Width * (double)dpi / columnDpi);
            columnDpi = dpi;
        }

        RefreshRowImages(packages.LogicalToDeviceUnits(16));
        // Wait for WinForms to finish adding the native ListView items after handle creation.
        packages.BeginInvoke(RefreshRecommendedRowFont);
    }

    private Icon? ReadInstalledVersionIcon(int size)
    {
        if (installedArtworkExecutable is not { } executable)
            return null;

        try { return System.Drawing.Icon.ExtractIcon(executable, 0, size); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            ExternalException or SecurityException)
        {
            return null;
        }
    }

    private void RefreshRecommendedRowFont()
    {
        if (!packages.IsHandleCreated)
            return;
        // ListView items do not receive DPI notifications for their custom fonts.
        var previousFont = recommendedRowFont;
        recommendedRowFont = new Font(packages.Font, FontStyle.Bold);
        foreach (ListViewItem item in packages.Items)
        {
            if (ReferenceEquals(item.Font, previousFont ?? upgradeFont))
                item.Font = recommendedRowFont;
        }
        previousFont?.Dispose();
    }

    private void RefreshRowImages(int size)
    {
        var images = new ImageList { ImageSize = new Size(size, size), ColorDepth = ColorDepth.Depth32Bit };
        _ = images.Handle;
        using (var empty = new Bitmap(size, size))
            images.Images.Add(empty);
        var muted = SystemInformation.HighContrast ? SystemColors.WindowText : SystemColors.GrayText;
        AddIcon(SystemInformation.HighContrast ? SystemColors.WindowText : Color.ForestGreen,
            (graphics, pen) => graphics.DrawLines(pen, [new Point(3, 8), new Point(7, 12), new Point(13, 4)]));
        AddIcon(muted, (graphics, pen) =>
        {
            graphics.DrawEllipse(pen, 2, 2, 12, 12);
            graphics.DrawLines(pen, [new Point(8, 5), new Point(8, 8), new Point(10, 9)]);
        });
        AddIcon(muted, (graphics, pen) =>
        {
            graphics.DrawLine(pen, 8, 2, 8, 10);
            graphics.DrawLines(pen, [new Point(5, 7), new Point(8, 10), new Point(11, 7)]);
            graphics.DrawLine(pen, 3, 13, 13, 13);
        });
        packages.SmallImageList = images;
        rowImages?.Dispose();
        rowImages = images;

        void AddIcon(Color color, Action<Graphics, Pen> draw)
        {
            using var icon = new Bitmap(size, size);
            using var graphics = Graphics.FromImage(icon);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.ScaleTransform(size / 16f, size / 16f);
            using var pen = new Pen(color, 1.7f)
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
            };
            draw(graphics, pen);
            images.Images.Add(icon);
        }
    }

    private void FitTitleColumn()
    {
        var title = packages.Columns[0];
        int otherColumns = packages.Columns.Cast<ColumnHeader>().Skip(1).Sum(column => column.Width);
        int available = packages.ClientSize.Width - otherColumns - packages.DeviceDpi / 5;
        if (available < title.Width)
            title.Width = Math.Max(packages.DeviceDpi, available);
    }

    private ListViewItem? RefreshPackages(Artifact? preferred = null)
    {
        var selection = preferred ?? SelectedArtifact;
        SetHoveredRow(null);
        string platform = UpdatePolicy.NativePlatform;
        string primary = registration?.Package ?? feed.Suite;
        var updaterRegistration = runningUpdaterVersion is null ? null :
            new SuiteRegistration(UpdatePolicy.UpdaterPackage, runningUpdaterVersion, null);
        var visible = feed.Artifacts.Where(artifact => updaterOnly ? artifact.Package == UpdatePolicy.UpdaterPackage :
                UpdatePolicy.IsVisibleInBrowser(artifact, showUpdaterArtifacts))
            .OrderByDescending(artifact => UpdatePolicy.TryReadNumericVersion(artifact.Version, out var version) ? version : null)
            .ToArray();
        ListViewItem? retainedSelection = null;
        ListViewItem? installedItem = null;
        packages.BeginUpdate();
        try
        {
            packages.Items.Clear();
            packages.Groups.Clear();
            AddGroup(feed.Title, visible.Where(artifact => artifact.Package == primary && artifact.Package != UpdatePolicy.UpdaterPackage),
                registration, related: false);
            AddGroup("Updater Client", visible.Where(artifact => artifact.Package == UpdatePolicy.UpdaterPackage),
                updaterRegistration, related: false);
            AddGroup("Related downloads", visible.Where(artifact => artifact.Package != primary && artifact.Package != UpdatePolicy.UpdaterPackage),
                null, related: true);
        }
        finally
        {
            packages.EndUpdate();
        }

        var upgrade = MarkUpdateChoices();
        return retainedSelection ?? upgrade ?? installedItem ?? (packages.Items.Count == 0 ? null : packages.Items[0]);

        void AddGroup(string title, IEnumerable<Artifact> artifacts, SuiteRegistration? packageRegistration, bool related)
        {
            var rows = artifacts.ToArray();
            if (rows.Length == 0)
                return;
            var group = new ListViewGroup(title, HorizontalAlignment.Left);
            packages.Groups.Add(group);
            var installed = rows.Where(artifact => UpdatePolicy.IsInstalled(artifact, packageRegistration, platform))
                .OrderByDescending(artifact => artifact.Platform == platform).FirstOrDefault();

            foreach (var artifact in rows)
            {
                var saved = related ? history.Find(artifact) : null;
                var marker = artifact == installed ? RowMarker.Installed :
                    UpdatePolicy.IsOlder(artifact, packageRegistration, platform) ? RowMarker.Older :
                    saved is not null ? RowMarker.Downloaded : RowMarker.None;
                string markerText = MarkerText(marker);
                string trackNames = string.Join(", ", artifact.Tracks);
                string requirementNames = string.Join(", ", artifact.Requirements.Where(
                    requirement => requirement != UpdatePolicy.ScopedUpdaterSetupCapability));
                var item = new ListViewItem(
                    [artifact.DisplayTitle, artifact.Version, artifact.Platform, trackNames, markerText],
                    (int)marker, group)
                {
                    Tag = artifact,
                    ToolTipText = artifact.Title + (markerText.Length == 0 ? "" : $"\r\n{markerText}") +
                        (trackNames.Length == 0 ? "" : $"\r\nTrack {trackNames}") +
                        (saved is null ? "" : $"\r\nSaved {saved.CompletedUtc.LocalDateTime:g}\r\n{saved.Path}") +
                        (requirementNames.Length == 0 ? "" : $"\r\nRequires {requirementNames}") +
                        (IsSkipped(artifact) ? "\r\nSkipped for automatic updates on every track." : "")
                };
                if (!SystemInformation.HighContrast && marker is RowMarker.Older or RowMarker.Downloaded)
                    item.ForeColor = SystemColors.GrayText;
                packages.Items.Add(item);
                if (marker == RowMarker.Installed)
                    installedItem ??= item;
                if (artifact == selection)
                    retainedSelection = item;
            }
        }
    }

    private static string MarkerText(RowMarker marker) => marker switch
    {
        RowMarker.Installed => "Installed",
        RowMarker.Older => "Older version",
        RowMarker.Downloaded => "Downloaded before",
        _ => "",
    };

    private ListViewItem? RowAt(Point point)
    {
        if (!packages.ClientRectangle.Contains(point))
            return null;
        // The native hit test stops at the last column. The remaining space still belongs to the row.
        return packages.HitTest(point).Item ?? packages.HitTest(TitleInset / 2, point.Y).Item;
    }

    private void SetHoveredRow(ListViewItem? item)
    {
        if (item == hoveredRow)
            return;
        rowTipDelay.Stop();
        toolTip.Hide(packages);
        hoveredRow = item;
        if (item is not null)
            rowTipDelay.Start();
    }

    private void ShowRowTip()
    {
        rowTipDelay.Stop();
        Point pointer = packages.PointToClient(Cursor.Position);
        if (hoveredRow is { } item && RowAt(pointer) == item)
            toolTip.Show(item.ToolTipText, packages, pointer.X + packages.LogicalToDeviceUnits(12),
                pointer.Y + packages.LogicalToDeviceUnits(20), RowTipDuration);
    }

    private void SelectPackage(ListViewItem item, bool revealUpdater = false)
    {
        ListViewItem? updater = null;
        if (revealUpdater)
        {
            var choices = packages.Items.Cast<ListViewItem>()
                .Where(row => ((Artifact)row.Tag!).Package == UpdatePolicy.UpdaterPackage).ToArray();
            updater = choices.FirstOrDefault(row => ((Artifact)row.Tag!).Id == updaterUpgrade?.Id) ??
                choices.FirstOrDefault(row => row.ImageIndex == (int)RowMarker.Installed) ?? choices.FirstOrDefault();
        }

        item = updater ?? item;
        item.Selected = true;
        item.Focused = true;
        item.EnsureVisible();
        if (updater?.Group is { } group)
        {
            // Wait for the options above the list to finish relayout before scrolling.
            packages.BeginInvoke(() =>
            {
                if (showUpdaterArtifacts && updater.ListView == packages)
                    ListViewGroupScroll.AlignHeader(packages, group);
            });
        }
    }

    private ListViewItem? MarkUpdateChoices()
    {
        var upgrade = skips?.Status == LauncherSkipReadStatus.Unreadable ? null :
            UpdatePolicy.FindUpgrade(feed, registration, UpdatePolicy.NativePlatform, track, skips?.Builds);
        ListViewItem? applicationChoice = null;
        ListViewItem? updaterChoice = null;
        foreach (ListViewItem item in packages.Items)
        {
            var artifact = (Artifact)item.Tag!;
            bool applicationUpdate = artifact.Id == upgrade?.Id;
            bool updaterAvailable = artifact.Id == updaterUpgrade?.Id;
            bool updaterUpdate = updaterAvailable && UpdaterSelfInstall.CanStart(artifact);
            bool recommended = applicationUpdate || updaterUpdate;
            item.Font = recommended ? recommendedRowFont ?? upgradeFont : null;
            string marker = MarkerText((RowMarker)item.ImageIndex);
            item.SubItems[4].Text = recommended ? "Recommended" : updaterAvailable ? "Newer version" :
                IsSkipped(artifact) ? (marker.Length == 0 ? "Skipped" : $"{marker} · skipped") : marker;
            if (applicationUpdate)
                applicationChoice = item;
            if (updaterUpdate)
                updaterChoice = item;
        }
        var chosen = applicationChoice ?? updaterChoice;
        if (transfer is null)
        {
            if (packages.Items.Count == 0)
                status.Set("No packages are available.");
            else if (skips?.Status == LauncherSkipReadStatus.Unreadable)
                status.Set("Couldn’t read which Launcher builds to skip.", PackageStatusKind.Error);
            else if (chosen is not null)
                status.Set("Available updates are in bold.");
            else if (tracks.SelectedIndex < 0 && track?.EndsWith('*') == true)
                status.Set($"{track} is no longer offered. Choose another track to resume updates.");
            else if (tracks.SelectedIndex < 0 && tracks.Items.Count > 0)
                status.Set("Choose a track to enable automatic application updates.");
            else if (historyReadFailed)
                status.Set("Some download history couldn’t be read.", PackageStatusKind.Error);
            else
                status.Set("Select a package to see its information page or download it.");
        }
        return chosen;
    }

    private void ChangeTrack()
    {
        if (tracks.SelectedItem is not string selection || selection == track)
            return;
        try
        {
            uint days = WindowsSettings.ReadCadenceDays(requestingSuite, selection);
            WindowsSettings.RecordTrack(requestingSuite, selection);
            track = selection;
            DisplayCadence(days);
            MarkUpdateChoices();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or SecurityException)
        {
            tracks.SelectedIndex = tracks.Items.IndexOf(track ?? UpdatePolicy.ReleaseTrack);
            status.Set("Couldn’t save the update track. The previous track is still selected.", PackageStatusKind.Error);
        }
    }

    private void DisplayCadence(uint days)
    {
        cadenceDays = days;
        cadence.Value = days;
    }

    private void ChangeCadence()
    {
        uint days = (uint)cadence.Value;
        if (days == cadenceDays)
            return;
        try
        {
            WindowsSettings.RecordCadenceDays(requestingSuite, track, days);
            cadenceDays = days;
            status.Set(days == 0 ? "Automatic checks are off." :
                days == 1 ? "Automatic checks are scheduled daily." : $"Automatic checks are scheduled every {days} days.",
                PackageStatusKind.Success);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or SecurityException)
        {
            DisplayCadence(cadenceDays);
            status.Set("Couldn’t save the automatic check interval.", PackageStatusKind.Error);
        }
    }

    private void UpdateButtons()
    {
        var artifact = SelectedArtifact;
        bool ready = transfer is null && artifact is not null;
        information.Enabled = ready;
        if (transfer is null)
        {
            download.SetAction("&Download…", CatalogButton.Symbol.Download);
            download.Enabled = ready;
        }
        else
        {
            download.SetAction("&Cancel", CatalogButton.Symbol.Cancel, CatalogButton.Accent.Cancel);
            download.Enabled = !setupRunning && !transfer.IsCancellationRequested;
        }
        bool canInstall = artifact is not null && CanInstall(artifact);
        if (artifact is not null && CanRestore(artifact))
            install.SetAction("&Revert…", CatalogButton.Symbol.Revert);
        else
            install.SetAction("&Install…", CatalogButton.Symbol.Bolt, CatalogButton.Accent.Install);
        install.Visible = canInstall;
        install.Enabled = ready && canInstall;
        bool canSkip = artifact is not null && CanSkipBuild(artifact);
        skipBuild.Visible = canSkip;
        skipBuild.Enabled = ready && canSkip;
        if (artifact is not null && canSkip)
        {
            bool skipped = IsSkipped(artifact);
            skipBuild.Text = skipped ? "A&llow build" : "S&kip build";
            toolTip.SetToolTip(skipBuild, skipped ? "Allow automatic updates to this build." :
                "Skip this build for automatic updates on every track.");
        }
        tracks.Enabled = transfer is null && tracks.Items.Count > 0;
        cadence.Enabled = transfer is null;
    }

    private bool CanInstall(Artifact artifact) =>
        ProductInstaller.CanInstall(feed.Suite, artifact, applicationScope) || UpdaterSelfInstall.CanStart(artifact);

    private bool CanSkipBuild(Artifact artifact) => skips is { Status: LauncherSkipReadStatus.Ready, Target: not null } &&
        artifact is { Package: "launcher", Kind: "installer" } &&
        (artifact.Platform == UpdatePolicy.NativePlatform || artifact.Platform == "any");

    private bool IsSkipped(Artifact artifact) => artifact.Package == "launcher" && skips?.Builds.Contains(artifact.Build) == true;

    private void ChangeBuildSkip()
    {
        if (transfer is not null || SelectedArtifact is not { } artifact || !CanSkipBuild(artifact) || skips?.Target is not { } target)
            return;
        bool skip = !IsSkipped(artifact);
        try
        {
            if (!LauncherSkipState.TrySet(target, artifact, skip))
            {
                status.Set("Launcher’s installation changed. Reopen Check now to manage skipped builds.", PackageStatusKind.Error);
                return;
            }
            skips = LauncherSkipState.Read(target.Scope);
            if (RefreshPackages(artifact) is { } selected)
                SelectPackage(selected);
            UpdateButtons();
            if (skips.Status == LauncherSkipReadStatus.Ready)
                status.Set(skip ? $"Automatic updates will skip Launcher {artifact.Version}." :
                    $"Cleared the automatic-update skip for Launcher {artifact.Version}.", PackageStatusKind.Success);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or SecurityException)
        {
            status.Set("Couldn’t save the Launcher build preference.", PackageStatusKind.Error);
        }
    }

    private void OpenInformationPage()
    {
        if (SelectedArtifact is { } artifact)
            OpenBrowserPage(artifact.InformationUri.AbsoluteUri, "Windows couldn’t open the information page.");
    }

    private void OpenBrowserPage(string url, string failureMessage)
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            status.Set(failureMessage, PackageStatusKind.Error);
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

        var restore = installAfterDownload && CanRestore(artifact) ? archiveRestore : null;
        if (restore is { } rollback)
        {
            string scope = rollback.Receipt.Target.Scope == InstallScope.Machine ? "all users" : "this Windows account";
            var confirmation = MessageBox.Show(this, $"Restore Launcher {artifact.Version} for {scope}?\n\n" +
                "Launcher will close while the verified package is restored. Your settings will be kept.",
                Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (confirmation != DialogResult.OK)
                return;
        }
        var destination = installAfterDownload ? null : ChooseDownloadPath(artifact);
        if (!installAfterDownload && destination is null)
            return;

        using var cancellation = new CancellationTokenSource();
        transfer = cancellation;
        UpdateButtons();
        download.Focus();
        status.Set($"Downloading and verifying {artifact.DisplayTitle} {artifact.Version}…");
        try
        {
            if (destination is not null)
            {
                await transport.DownloadAsync(artifact, destination, cancellation.Token);
                string saved = $"Verified and saved {Path.GetFileName(destination)}.";
                status.Set(saved, PackageStatusKind.Success);
                string primary = registration?.Package ?? feed.Suite;
                if (artifact.Package != primary && artifact.Package != UpdatePolicy.UpdaterPackage)
                {
                    var completed = DateTimeOffset.UtcNow;
                    if (!await Task.Run(() => history.TryRecord(artifact, destination, completed)))
                        status.Set(saved + " Download history couldn’t be saved.", PackageStatusKind.Error);
                    if (RefreshPackages() is { } selection)
                        SelectPackage(selection);
                }
            }
            else if (restore is { } target)
            {
                status.Set("Downloading and verifying both Launcher packages…");
                var result = await LauncherArchiveRestore.RunAsync(target.Receipt, target.Current, target.Previous,
                    transport, cancellation.Token, () =>
                    {
                        setupRunning = true;
                        UpdateButtons();
                        status.Set($"Restoring Launcher {artifact.Version}…");
                    });
                if (result.Restored)
                {
                    MessageBox.Show(this, result.Notice, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    closeAfterTransfer = true;
                }
                else
                    status.Set(result.Notice, PackageStatusKind.Error);
            }
            else if (artifact.Package == UpdatePolicy.UpdaterPackage)
            {
                var progress = new Progress<string>(message =>
                {
                    if (transfer == cancellation && !IsDisposed)
                        status.Set(message);
                });
                await UpdaterSelfInstall.StartManualAsync(artifact, transport, requestingSuite, updaterOnly ? null : feed.Title, applicationScope, anchor,
                    cancellation.Token, progress);
                updaterHandoffAccepted = true;
                closeAfterTransfer = true;
            }
            else
            {
                await InstallPackageAsync(artifact, cancellation.Token);
            }
        }
        catch (OperationCanceledException)
        {
            if (cancellation.IsCancellationRequested)
                status.Set("Download canceled.");
            else
                status.Set("The download timed out.", PackageStatusKind.Error);
        }
        catch (UpdateException error)
        {
            status.Set(error.Message, PackageStatusKind.Error);
        }
        catch (InvalidDataException)
        {
            status.Set("The installer archive couldn’t be opened safely.", PackageStatusKind.Error);
        }
        catch (Win32Exception error)
        {
            if (error.NativeErrorCode == 1223)
                status.Set("Setup canceled.");
            else
                status.Set("Windows couldn’t start Setup.", PackageStatusKind.Error);
        }
        catch (IOException)
        {
            status.Set(installAfterDownload ? "Couldn’t prepare Setup. Check the temporary folder and try again." :
                "The download couldn’t be saved. Check the destination and try again.", PackageStatusKind.Error);
        }
        catch (UnauthorizedAccessException)
        {
            status.Set("Windows denied access to the destination. Choose a different folder.", PackageStatusKind.Error);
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

    private async Task DownloadOrCancelAsync()
    {
        if (transfer is null)
        {
            await DownloadSelectedAsync(installAfterDownload: false);
        }
        else if (download.Enabled)
        {
            transfer.Cancel();
            UpdateButtons();
        }
    }

    private async Task InstallPackageAsync(Artifact artifact, CancellationToken cancellationToken)
    {
        using var setup = await ProductInstaller.PrepareAsync(transport, artifact, cancellationToken,
            () => status.Set("Verifying the publisher and extracting Setup…"));
        cancellationToken.ThrowIfCancellationRequested();
        setupRunning = true;
        UpdateButtons();
        status.Set($"Follow {feed.Title} Setup to install the update.");
        var attempt = await setup.RunAsync(applicationScope);
        startupPlan = attempt?.Startup;
        setupReview = await Task.Run(() => setup.CompleteLauncherSetup(requestingSuite, attempt));
        if (setupReview is not null || startupPlan is not null)
            closeAfterTransfer = true;
        status.Set($"{feed.Title} Setup closed.");
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _ = cadence.Value;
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
            recommendedRowFont?.Dispose();
            rowTipDelay.Dispose();
            toolTip.Dispose();
            upgradeFont.Dispose();
            installedVersionIcon?.Dispose();
            catalogIcon.Dispose();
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
