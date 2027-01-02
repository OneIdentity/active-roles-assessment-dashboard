using ActiveRoles.Dashboard.AssessmentTool.Engine;
using ActiveRoles.Dashboard.AssessmentTool.UI;
using ActiveRoles.Dashboard.Assessments;
using ActiveRoles.Dashboard.Models;

namespace ActiveRoles.Dashboard.AssessmentTool;

/// <summary>
/// IRIS-styled assessment window: choose areas and connection targets, run with a per-action
/// progress list, then view the grade and fixed findings per area and target. Progress and errors
/// are shown in the window only.
/// </summary>
internal sealed class MainForm : Form
{
    private const int ContentWidth = 860;

    private readonly CheckBox _ad = AreaCheck("Active Directory", true);
    private readonly CheckBox _entra = AreaCheck("Entra ID", false);
    private readonly CheckBox _exchange = AreaCheck("Exchange", false);
    private readonly RadioButton _exOnPrem = Radio("On-premises (uses the Active Directory domains)", true);
    private readonly RadioButton _exOnline = Radio("Exchange Online (uses the Entra ID tenants)", false);

    private readonly TextBox _server = Input("Domain or domain controller (blank = current domain)");
    private readonly TextBox _user = Input("DOMAIN\\user (blank = current user)");
    private readonly TextBox _password = Input("Password", password: true);
    private readonly ListBox _domainList = TargetList();
    private readonly List<DomainTarget> _domains = [];

    private readonly TextBox _tenant = Input("Tenant ID or primary domain");
    private readonly TextBox _client = Input("Application (client) ID");
    private readonly ListBox _tenantList = TargetList();
    private readonly List<TenantTarget> _tenants = [];

    private readonly IrisCard _exchangeCard;
    private readonly IrisCard _adCard;
    private readonly IrisCard _entraCard;

    private readonly IrisButton _run = new("Run assessment", true);
    private readonly IrisButton _cancel = new("Close", false);
    private readonly IrisButton _back = new("New assessment", false) { Visible = false };
    private readonly Label _validation = Iris.Text(string.Empty, Iris.BodyXs, Iris.ContentError);

    private readonly FlowLayoutPanel _setupPage;
    private readonly FlowLayoutPanel _runPage;
    private readonly DataGridView _steps = new();
    private readonly FlowLayoutPanel _results = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
    private readonly Label _runTitle = Iris.Text("Assessment in progress", Iris.TitleL, Iris.ContentPrimary);
    private readonly Bitmap _ok = Iris.StatusIcon(true);
    private readonly Bitmap _fail = Iris.StatusIcon(false);
    private readonly Bitmap _blank = new(1, 1);
    private CancellationTokenSource? _cts;

    public MainForm()
    {
        Text = "Active Roles Assessment";
        ClientSize = new Size(ContentWidth + 60, 780);
        MinimumSize = new Size(760, 600);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Iris.BackgroundSecondary;
        Font = Iris.BodyS;

        _exchangeCard = Section("Exchange source", "Choose where Exchange data is read from.",
            Stack(_exOnPrem, _exOnline));
        _adCard = Section("Active Directory domains", "Add each domain to assess. Leave the user blank to use your Windows sign-in.",
            TargetEditor(_domainList, AddDomain, RemoveDomain, ("Domain", _server), ("User", _user), ("Password", _password)));
        _entraCard = Section("Entra ID tenants", "Add each tenant to assess. Sign-in uses the application registered in that tenant with delegated User.Read.All, Group.Read.All and Directory.Read.All.",
            TargetEditor(_tenantList, AddTenant, RemoveTenant, ("Tenant", _tenant), ("App ID", _client)));

        var areas = Section("What to assess", "Select one or more areas.", Row(_ad, _entra, _exchange));

        _setupPage = Page();
        _setupPage.Controls.AddRange([areas, _exchangeCard, _adCard, _entraCard]);

        _runPage = Page();
        _runPage.Visible = false;
        ConfigureSteps();
        var progressCard = Section("Progress", string.Empty, _steps);
        _runPage.Controls.AddRange([_runTitle, progressCard, _results]);

        var body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(30, 20, 30, 20) };
        body.Controls.Add(_runPage);
        body.Controls.Add(_setupPage);

        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 64,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(30, 14, 30, 14),
            BackColor = Iris.BackgroundPrimary
        };
        footer.Paint += (_, e) => { using var p = new Pen(Iris.BorderMuted); e.Graphics.DrawLine(p, 0, 0, footer.Width, 0); };
        _validation.Margin = new Padding(0, 10, 16, 0);
        footer.Controls.AddRange([_run, _cancel, _back, _validation]);

        Controls.Add(body);
        Controls.Add(footer);
        Controls.Add(Header());

        _run.Click += async (_, _) => await RunAsync();
        _cancel.Click += (_, _) =>
        {
            if (_cts == null) { Close(); return; }
            _cancel.Enabled = false;
            _cts.Cancel();
        };
        _back.Click += (_, _) => ShowSetup();
        foreach (var c in new Control[] { _ad, _entra, _exchange, _exOnPrem, _exOnline })
            c.Click += (_, _) => UpdateVisibility();
        UpdateVisibility();
    }

    private static Control Header()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 72, BackColor = Iris.BackgroundPrimary };
        header.Paint += (_, e) =>
        {
            using var brand = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, header.Width, 4), Iris.BaseBrand, ColorTranslator.FromHtml("#00bba7"), 0f);
            e.Graphics.FillRectangle(brand, 0, 0, header.Width, 4);
            using var p = new Pen(Iris.BorderMuted);
            e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1);
        };
        var title = Iris.Text("Active Roles Assessment", Iris.TitleXl, Iris.ContentPrimary);
        title.Location = new Point(30, 12);
        var subtitle = Iris.Text("A quick security posture check for Active Directory, Entra ID and Exchange", Iris.BodyXs, Iris.ContentTertiary);
        subtitle.Location = new Point(32, 44);
        header.Controls.AddRange([title, subtitle]);
        return header;
    }

    #region Layout helpers

    private static FlowLayoutPanel Page() => new()
    {
        Dock = DockStyle.Top,
        AutoSize = true,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        BackColor = Iris.BackgroundSecondary
    };

    private static IrisCard Section(string title, string description, Control content)
    {
        var card = new IrisCard { Width = ContentWidth, MinimumSize = new Size(ContentWidth, 0), AutoSize = true, Margin = new Padding(0, 0, 0, 16) };
        var stack = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Top, BackColor = Iris.BackgroundPrimary };
        stack.Controls.Add(Iris.Text(title, Iris.TitleM, Iris.ContentPrimary));
        if (!string.IsNullOrEmpty(description))
        {
            var d = Iris.Text(description, Iris.BodyXs, Iris.ContentTertiary, ContentWidth - 40);
            d.Margin = new Padding(0, 0, 0, 12);
            stack.Controls.Add(d);
        }
        stack.Controls.Add(content);
        card.Controls.Add(stack);
        return card;
    }

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Iris.BackgroundPrimary, Margin = Padding.Empty };
        p.Controls.AddRange(controls);
        return p;
    }

    private static FlowLayoutPanel Stack(params Control[] controls)
    {
        var p = Row(controls);
        p.FlowDirection = FlowDirection.TopDown;
        return p;
    }

    private static CheckBox AreaCheck(string text, bool on) => new()
    {
        Text = text, Checked = on, AutoSize = true, Font = Iris.LabelS, ForeColor = Iris.ContentPrimary,
        Margin = new Padding(0, 0, 28, 0), Cursor = Cursors.Hand
    };

    private static RadioButton Radio(string text, bool on) => new()
    {
        Text = text, Checked = on, AutoSize = true, ForeColor = Iris.ContentSecondary, Font = Iris.BodyS, Margin = new Padding(0, 0, 0, 6)
    };

    private static TextBox Input(string placeholder, bool password = false) => new()
    {
        PlaceholderText = placeholder, UseSystemPasswordChar = password, Width = 560, BorderStyle = BorderStyle.FixedSingle,
        Font = Iris.BodyS, ForeColor = Iris.ContentPrimary, Margin = new Padding(0, 0, 0, 8)
    };

    private static ListBox TargetList() => new()
    {
        Width = 560, Height = 78, BorderStyle = BorderStyle.FixedSingle, Font = Iris.BodyS, ForeColor = Iris.ContentPrimary,
        BackColor = Iris.BackgroundSecondary, IntegralHeight = false, Margin = new Padding(0, 4, 0, 0)
    };

    private static Control TargetEditor(ListBox list, Action add, Action remove, params (string Label, TextBox Box)[] fields)
    {
        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, BackColor = Iris.BackgroundPrimary, Margin = Padding.Empty };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        foreach (var (label, box) in fields)
        {
            var l = Iris.Text(label, Iris.LabelS, Iris.ContentSecondary);
            l.Margin = new Padding(0, 5, 8, 0);
            grid.Controls.Add(l);
            grid.Controls.Add(box);
            box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; add(); } };
        }

        var addButton = new IrisButton("Add", false) { Margin = new Padding(0, 0, 8, 0) };
        var removeButton = new IrisButton("Remove selected", false);
        addButton.Click += (_, _) => add();
        removeButton.Click += (_, _) => remove();
        grid.Controls.Add(new Label { AutoSize = true });
        grid.Controls.Add(Row(addButton, removeButton));
        grid.Controls.Add(new Label { AutoSize = true });
        grid.Controls.Add(list);
        return grid;
    }

    #endregion

    #region Targets

    private void AddDomain()
    {
        var target = new DomainTarget { Server = _server.Text.Trim(), User = _user.Text.Trim(), Password = _password.Text };
        if (_domains.Any(d => d.Display.Equals(target.Display, StringComparison.OrdinalIgnoreCase)))
        {
            ShowValidation($"{target.Display} has already been added.");
            return;
        }
        _domains.Add(target);
        _domainList.Items.Add(target);
        _server.Clear(); _user.Clear(); _password.Clear();
        _server.Focus();
        UpdateVisibility();
    }

    private void RemoveDomain()
    {
        if (_domainList.SelectedItem is not DomainTarget d) return;
        d.Password = string.Empty;
        _domains.Remove(d);
        _domainList.Items.Remove(d);
        UpdateVisibility();
    }

    private void AddTenant()
    {
        if (string.IsNullOrWhiteSpace(_tenant.Text) || string.IsNullOrWhiteSpace(_client.Text))
        {
            ShowValidation("Enter both a tenant and an application (client) ID.");
            return;
        }
        var target = new TenantTarget { TenantId = _tenant.Text.Trim(), ClientId = _client.Text.Trim() };
        if (_tenants.Any(t => t.Display.Equals(target.Display, StringComparison.OrdinalIgnoreCase)))
        {
            ShowValidation($"{target.Display} has already been added.");
            return;
        }
        _tenants.Add(target);
        _tenantList.Items.Add(target);
        _tenant.Clear();
        _tenant.Focus();
        UpdateVisibility();
    }

    private void RemoveTenant()
    {
        if (_tenantList.SelectedItem is not TenantTarget t) return;
        _tenants.Remove(t);
        _tenantList.Items.Remove(t);
        UpdateVisibility();
    }

    #endregion

    private ToolOptions ReadOptions()
    {
        var o = new ToolOptions
        {
            AssessActiveDirectory = _ad.Checked,
            AssessEntraId = _entra.Checked,
            AssessExchange = _exchange.Checked,
            ExchangeSource = _exOnline.Checked ? ExchangeSource.Online : ExchangeSource.OnPremises
        };
        if (o.NeedsLdap) o.Domains.AddRange(_domains.Select(d => new DomainTarget { Server = d.Server, User = d.User, Password = d.Password }));
        if (o.NeedsGraph) o.Tenants.AddRange(_tenants);
        return o;
    }

    private void UpdateVisibility()
    {
        var o = ReadOptions();
        _exchangeCard.Visible = o.AssessExchange;
        _adCard.Visible = o.NeedsLdap;
        _entraCard.Visible = o.NeedsGraph;
        _run.Enabled = Validate(o) == null;
        ShowValidation(o.SelectedAreas().Any() ? Validate(o) ?? string.Empty : "Select at least one area.");
    }

    private string? Validate(ToolOptions o)
    {
        if (!o.SelectedAreas().Any()) return "Select at least one area.";
        if (o.NeedsLdap && _domains.Count == 0) return "Add at least one Active Directory domain.";
        if (o.NeedsGraph && _tenants.Count == 0) return "Add at least one Entra ID tenant.";
        return null;
    }

    private void ShowValidation(string message) => _validation.Text = message;

    private void ShowSetup()
    {
        _runPage.Visible = false;
        _setupPage.Visible = true;
        _back.Visible = false;
        _run.Visible = true;
        UpdateVisibility();
    }

    private async Task RunAsync()
    {
        var options = ReadOptions();
        if (Validate(options) is { } error)
        {
            ShowValidation(error);
            return;
        }

        foreach (var d in _domains) d.Password = string.Empty;
        _setupPage.Visible = false;
        _runPage.Visible = true;
        _runTitle.Text = "Assessment in progress";
        _steps.Rows.Clear();
        _results.Controls.Clear();
        _run.Visible = false;
        _cancel.Text = "Cancel";
        _cancel.Enabled = true;
        _validation.Text = string.Empty;
        _cts = new CancellationTokenSource();
        var progress = new Progress<StepUpdate>(ApplyStep);
        try
        {
            var results = await Task.Run(() => new AssessmentRunner(new AssessmentEngine()).RunAsync(options, progress, _cts.Token));
            _runTitle.Text = "Assessment results";
            ShowResults(results);
        }
        catch (OperationCanceledException)
        {
            _runTitle.Text = "Assessment cancelled";
            _validation.Text = "Collected data was discarded.";
        }
        catch (Exception ex)
        {
            _runTitle.Text = "Assessment failed";
            _validation.Text = ex.Message;
        }
        finally
        {
            options.ClearSecrets();
            _cts.Dispose();
            _cts = null;
            _cancel.Text = "Close";
            _cancel.Enabled = true;
            _back.Visible = true;
        }
    }

    #region Progress list

    private void ConfigureSteps()
    {
        _steps.Width = ContentWidth - 34;
        _steps.Height = 220;
        _steps.ReadOnly = true;
        _steps.AllowUserToAddRows = false;
        _steps.AllowUserToDeleteRows = false;
        _steps.AllowUserToResizeRows = false;
        _steps.RowHeadersVisible = false;
        _steps.MultiSelect = false;
        _steps.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _steps.BorderStyle = BorderStyle.None;
        _steps.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        _steps.GridColor = Iris.BorderMuted;
        _steps.BackgroundColor = Iris.BackgroundPrimary;
        _steps.EnableHeadersVisualStyles = false;
        _steps.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        _steps.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _steps.ColumnHeadersHeight = 34;
        _steps.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Iris.BackgroundSecondary, ForeColor = Iris.ContentSecondary, Font = Iris.LabelS,
            SelectionBackColor = Iris.BackgroundSecondary, Padding = new Padding(6, 0, 0, 0)
        };
        _steps.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Iris.BackgroundPrimary, ForeColor = Iris.ContentPrimary, Font = Iris.BodyS,
            SelectionBackColor = Iris.BackgroundBrand, SelectionForeColor = Iris.ContentPrimary, Padding = new Padding(6, 0, 0, 0)
        };
        _steps.RowTemplate.Height = 32;

        _steps.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Action", Width = 300 });
        _steps.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Status", Width = 110 });
        _steps.Columns.Add(new DataGridViewImageColumn { HeaderText = "Result", Width = 70, ImageLayout = DataGridViewImageCellLayout.Normal, DefaultCellStyle = { NullValue = null, Alignment = DataGridViewContentAlignment.MiddleCenter } });
        _steps.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Details", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, DefaultCellStyle = { ForeColor = Iris.ContentTertiary } });
        foreach (DataGridViewColumn c in _steps.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
    }

    private void ApplyStep(StepUpdate u)
    {
        while (_steps.Rows.Count <= u.Id)
            _steps.Rows.Add(string.Empty, string.Empty, _blank, string.Empty);
        var row = _steps.Rows[u.Id];
        row.Cells[0].Value = u.Action;
        row.Cells[1].Value = u.State switch
        {
            StepState.Pending => "Pending",
            StepState.InProgress => "In progress",
            _ => "Completed"
        };
        row.Cells[1].Style.ForeColor = u.State switch
        {
            StepState.Pending => Iris.ContentTertiary,
            StepState.InProgress => Iris.ContentBrand,
            _ => Iris.ContentPrimary
        };
        row.Cells[1].Style.Font = u.State == StepState.InProgress ? Iris.LabelS : Iris.BodyS;
        row.Cells[2].Value = u.Success switch { true => _ok, false => _fail, _ => _blank };
        if (u.State != StepState.Pending) row.Cells[3].Value = u.Detail;
        row.Cells[3].ToolTipText = u.Detail;
        if (u.State == StepState.InProgress) _steps.FirstDisplayedScrollingRowIndex = Math.Max(0, u.Id - 3);
        _steps.ClearSelection();
    }

    #endregion

    #region Results

    private void ShowResults(IReadOnlyList<TeaserResult> results)
    {
        _results.SuspendLayout();
        foreach (var r in results)
            _results.Controls.Add(ResultCard(r));

        if (RiskStatement.For(results) is { } statement)
        {
            var impact = new IrisCard { Width = ContentWidth, MinimumSize = new Size(ContentWidth, 0), AutoSize = true, Margin = new Padding(0, 0, 0, 16) };
            impact.Controls.Add(Stack(
                Iris.Text("What this means", Iris.TitleM, Iris.ContentPrimary),
                Iris.Text(statement, Iris.BodyS, Iris.ContentSecondary, ContentWidth - 40),
                Iris.Text(RiskStatement.Disclaimer, Iris.BodyS, Iris.ContentTertiary, ContentWidth - 40)));
            _results.Controls.Add(impact);
        }

        var cta = new IrisCard { Width = ContentWidth, MinimumSize = new Size(ContentWidth, 0), AutoSize = true, BackColor = Iris.BackgroundBrand, BorderColor = Iris.BadgeInfo, Margin = new Padding(0, 0, 0, 16) };
        var ctaStack = Stack(
            Iris.Text("Want the complete picture?", Iris.TitleM, Iris.ContentPrimary),
            Iris.Text("This assessment shows two checks per area. Contact One Identity for the full assessment with every finding, affected objects and remediation guidance.", Iris.BodyS, Iris.ContentSecondary, ContentWidth - 40));
        ctaStack.BackColor = Iris.BackgroundBrand;
        cta.Controls.Add(ctaStack);
        _results.Controls.Add(cta);
        _results.ResumeLayout();
    }

    private static Control ResultCard(TeaserResult r)
    {
        var color = r.Error != null ? Iris.ContentTertiary : GradeColor(r.Grade);
        var card = new IrisCard { Width = ContentWidth, MinimumSize = new Size(ContentWidth, 0), AutoSize = true, AccentColor = color, Margin = new Padding(0, 0, 0, 16), Padding = new Padding(24, 16, 16, 16) };
        var stack = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Top, BackColor = Iris.BackgroundPrimary };

        var heading = Stack(
            Iris.Text(TeaserRules.DisplayName(r.Area), Iris.TitleL, Iris.ContentPrimary),
            Iris.Text(r.Target, Iris.BodyS, Iris.ContentTertiary));

        if (r.Error != null)
        {
            stack.Controls.Add(heading);
            var err = Row(new PictureBox { Image = Iris.StatusIcon(false, 18), Size = new Size(18, 18), Margin = new Padding(0, 2, 8, 0) },
                Iris.Text($"Could not be assessed: {r.Error}", Iris.BodyS, Iris.ContentError, ContentWidth - 90));
            err.Margin = new Padding(0, 8, 0, 0);
            stack.Controls.Add(err);
            card.Controls.Add(stack);
            return card;
        }

        var passed = Math.Max(0, r.TotalChecks - r.FailCount - r.WarnCount);
        var badges = Row(
            new IrisBadge($"{r.FailCount} failed", Iris.BackgroundError, Iris.BadgeError, Iris.ContentError),
            new IrisBadge($"{r.WarnCount} warnings", Iris.BackgroundWarning, Iris.BadgeWarning, Iris.ContentWarning),
            new IrisBadge($"{passed} passed", Iris.BackgroundSuccess, Iris.BadgeSuccess, Iris.ContentSuccess));
        badges.Margin = new Padding(0, 8, 0, 0);
        heading.Controls.Add(Iris.Text(GradeLabel(r.Grade), Iris.LabelS, color));
        heading.Controls.Add(badges);
        stack.Controls.Add(Row(new GradeRing(r.Grade, r.Score, color), heading));

        var divider = new Panel { Height = 1, Width = ContentWidth - 48, BackColor = Iris.BorderMuted, Margin = new Padding(0, 16, 0, 12) };
        stack.Controls.Add(divider);
        stack.Controls.Add(Iris.Text("Key findings", Iris.LabelS, Iris.ContentSecondary));
        foreach (var f in r.Findings)
            stack.Controls.Add(FindingRow(f));

        card.Controls.Add(stack);
        return card;
    }

    private static Control FindingRow(TeaserFinding f)
    {
        var (statusText, back, border, fore) = f.Status switch
        {
            AssessmentStatus.Pass => ("Passed", Iris.BackgroundSuccess, Iris.BadgeSuccess, Iris.ContentSuccess),
            AssessmentStatus.Warning => ("Warning", Iris.BackgroundWarning, Iris.BadgeWarning, Iris.ContentWarning),
            AssessmentStatus.Fail => ("Failed", Iris.BackgroundError, Iris.BadgeError, Iris.ContentError),
            _ => ("Not assessed", Iris.BackgroundSecondary, Iris.BorderDefault, Iris.ContentTertiary)
        };
        var severity = f.Severity.ToString();
        var (sBack, sBorder, sFore) = severity switch
        {
            "Critical" or "High" => (Iris.BackgroundError, Iris.BadgeError, Iris.ContentError),
            "Medium" => (Iris.BackgroundWarning, Iris.BadgeWarning, Iris.ContentWarning),
            _ => (Iris.BackgroundSecondary, Iris.BorderDefault, Iris.ContentSecondary)
        };

        var panel = new IrisCard { Width = ContentWidth - 48, MinimumSize = new Size(ContentWidth - 48, 0), AutoSize = true, BackColor = Iris.BackgroundSecondary, BorderColor = Iris.BorderMuted,
            Padding = new Padding(12), Margin = new Padding(0, 6, 0, 0)
        };
        var inner = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Top, BackColor = Iris.BackgroundSecondary };
        var title = Iris.Text(f.Title, Iris.LabelS, Iris.ContentPrimary, ContentWidth - 300);
        title.Margin = new Padding(0, 2, 12, 0);
        var top = Row(title, new IrisBadge(severity, sBack, sBorder, sFore), new IrisBadge(statusText, back, border, fore));
        top.BackColor = Iris.BackgroundSecondary;
        inner.Controls.Add(top);
        if (f.Status is AssessmentStatus.Fail or AssessmentStatus.Warning && !string.IsNullOrWhiteSpace(f.Recommendation))
        {
            var rec = Iris.Text(f.Recommendation, Iris.BodyS, Iris.ContentSecondary, ContentWidth - 90);
            rec.Margin = new Padding(0, 6, 0, 0);
            inner.Controls.Add(rec);
        }
        panel.Controls.Add(inner);
        return panel;
    }

    private static string GradeLabel(string grade) => grade switch
    {
        "A" => "Excellent",
        "B" => "Good",
        "C" => "Fair",
        "D" => "Poor",
        _ => "Critical"
    };

    private static Color GradeColor(string grade) => grade switch
    {
        "A" or "B" => Iris.ContentSuccess,
        "C" => Iris.ContentWarning,
        _ => Iris.ContentError
    };

    #endregion

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _cts?.Cancel();
        foreach (var d in _domains) d.Password = string.Empty;
        base.OnFormClosing(e);
    }
}
