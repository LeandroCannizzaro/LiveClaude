using System.Collections.ObjectModel;
using System.Globalization;
using LiveClaude.Abstractions;
using LiveClaude.Cli.Cli;
using LiveClaude.Core.Config;
using LiveClaude.Core.Model;
using LiveClaude.Core.Products;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace LiveClaude.TgCli.Tui;

/// <summary>
/// Interactive editable forms for Sessions and Settings using native Terminal.Gui v2 widgets
/// (TextField, CheckBox, OptionSelector, Dialog + ListView, Button). Every container explicitly
/// sets CanFocus = true so child controls can always receive mouse and keyboard focus.
/// </summary>
internal static class TgEditableViews
{
    public static TgTabHandle CreateSessionsTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill(), CanFocus = true };

        var leftFrame = new FrameView
        {
            Title = "Sessions",
            X = 0,
            Y = 0,
            Width = Dim.Percent(28),
            Height = Dim.Fill(2),
            CanFocus = true
        };

        var items = new ObservableCollection<string>();
        var list = new ListView
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            Source = new ListWrapper<string>(items)
        };
        leftFrame.Add(list);

        var btnNew = new Button { X = 1, Y = Pos.AnchorEnd(1), Text = "New" };
        var btnDelete = new Button { X = Pos.Right(btnNew) + 2, Y = Pos.AnchorEnd(1), Text = "Delete" };

        var form = new FrameView
        {
            Title = "Session Editor",
            X = Pos.Right(leftFrame) + 1,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(6),
            CanFocus = true
        };

        var previewFrame = new FrameView
        {
            Title = "Command Preview",
            X = Pos.Right(leftFrame) + 1,
            Y = Pos.Bottom(form),
            Width = Dim.Fill(),
            Height = 4,
            CanFocus = false
        };
        var lblPreview = new Label { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(), Text = "" };
        previewFrame.Add(lblPreview);

        var suppressEvents = false;
        SessionConfig draft = new();

        var lblName = new Label { X = 0, Y = 0, Width = 18, Text = "Name:" };
        var txtName = new TextField { X = 18, Y = 0, Width = Dim.Fill(1) };
        TgClipboard.BindExtraPasteKeys(txtName);

        var lblDir = new Label { X = 0, Y = 1, Width = 18, Text = "Directory:" };
        var btnBrowseDir = new Button { X = Pos.AnchorEnd() - 1, Y = 1, Text = "Browse..." };
        var txtDir = new PathTextField { X = 18, Y = 1, Width = Dim.Fill(15) };

        var products = ProductHost.All;
        var productIds = products.Select(p => p.Id).ToArray();
        var productLabels = products.Select(p => p.DisplayName).ToArray();
        var lblProduct = new Label { X = 0, Y = 2, Width = 18, Text = "Product:" };
        var selProduct = new OptionSelector
        {
            X = 18,
            Y = 2,
            Orientation = Orientation.Horizontal,
            Labels = productLabels
        };

        var chkEnabled = new CheckBox { X = 0, Y = 3, Text = "Enabled" };
        var chkAutoStart = new CheckBox { X = 18, Y = 3, Text = "Start with supervisor" };

        // --- Claude-specific panel ---
        var claudePanel = new View { X = 0, Y = 5, Width = Dim.Fill(), Height = 6, CanFocus = true };
        var spawnValues = Enum.GetValues<SpawnMode>();
        var lblSpawn = new Label { X = 0, Y = 0, Width = 18, Text = "Spawn Mode:" };
        var selSpawn = new OptionSelector
        {
            X = 18,
            Y = 0,
            Orientation = Orientation.Horizontal,
            Labels = spawnValues.Select(v => v.ToString()).ToArray()
        };

        var permValues = Enum.GetValues<PermissionMode>();
        var lblPerm = new Label { X = 0, Y = 1, Width = 18, Text = "Permission Mode:" };
        var btnPerm = new Button { X = 18, Y = 1, Text = draft.PermissionMode.ToString() };

        var lblCap = new Label { X = 0, Y = 2, Width = 18, Text = "Capacity (1-32):" };
        var txtCap = new TextField { X = 18, Y = 2, Width = 8 };
        var chkPreCreate = new CheckBox { X = 28, Y = 2, Text = "Pre-create session" };

        var chkContinue = new CheckBox { X = 0, Y = 3, Text = "Continue previous" };
        var chkSandbox = new CheckBox { X = 22, Y = 3, Text = "Sandbox" };
        var chkVerbose = new CheckBox { X = 36, Y = 3, Text = "Verbose" };

        var lblModel = new Label { X = 0, Y = 4, Width = 18, Text = "Model:" };
        var txtModel = new TextField { X = 18, Y = 4, Width = Dim.Fill(1) };

        var lblSessionId = new Label { X = 0, Y = 5, Width = 18, Text = "Session Id:" };
        var txtSessionId = new TextField { X = 18, Y = 5, Width = Dim.Fill(1) };

        claudePanel.Add(lblSpawn, selSpawn, lblPerm, btnPerm, lblCap, txtCap, chkPreCreate, chkContinue, chkSandbox, chkVerbose, lblModel, txtModel, lblSessionId, txtSessionId);

        // --- Antigravity-specific panel ---
        var agPanel = new View { X = 0, Y = 5, Width = Dim.Fill(), Height = 6, CanFocus = true, Visible = false };
        var lblAgMode = new Label { X = 0, Y = 0, Width = 18, Text = "Mode:" };
        var txtAgMode = new TextField { X = 18, Y = 0, Width = 22 };
        var lblAgEffort = new Label { X = 42, Y = 0, Width = 9, Text = "Effort:" };
        var txtAgEffort = new TextField { X = 51, Y = 0, Width = 14 };

        var lblAgModel = new Label { X = 0, Y = 1, Width = 18, Text = "Model:" };
        var txtAgModel = new TextField { X = 18, Y = 1, Width = Dim.Fill(1) };

        var lblAgProject = new Label { X = 0, Y = 2, Width = 18, Text = "Project:" };
        var txtAgProject = new TextField { X = 18, Y = 2, Width = Dim.Fill(1) };

        var lblAgConv = new Label { X = 0, Y = 3, Width = 18, Text = "Conversation Id:" };
        var txtAgConv = new TextField { X = 18, Y = 3, Width = Dim.Fill(1) };

        var chkAgContinue = new CheckBox { X = 0, Y = 4, Text = "Continue previous" };
        var chkAgSandbox = new CheckBox { X = 22, Y = 4, Text = "Sandbox" };
        var chkAgSkipPerm = new CheckBox { X = 36, Y = 4, Text = "Skip permissions" };

        agPanel.Add(lblAgMode, txtAgMode, lblAgEffort, txtAgEffort, lblAgModel, txtAgModel, lblAgProject, txtAgProject, lblAgConv, txtAgConv, chkAgContinue, chkAgSandbox, chkAgSkipPerm);

        // --- Cursor-specific panel ---
        var cursorPanel = new View { X = 0, Y = 5, Width = Dim.Fill(), Height = 4, CanFocus = true, Visible = false };
        var chkCurVerbose = new CheckBox { X = 0, Y = 0, Text = "Verbose" };
        var chkCurDebug = new CheckBox { X = 14, Y = 0, Text = "Debug" };
        var chkCurLogin = new CheckBox { X = 26, Y = 0, Text = "Run Login in Terminal" };
        var lblCurKey = new Label { X = 0, Y = 1, Width = 18, Text = "API Key Path:" };
        var txtCurKey = new PathTextField { X = 18, Y = 1, Width = Dim.Fill(1) };
        var lblCurTok = new Label { X = 0, Y = 2, Width = 18, Text = "Auth Token File:" };
        var txtCurTok = new PathTextField { X = 18, Y = 2, Width = Dim.Fill(1) };
        cursorPanel.Add(chkCurVerbose, chkCurDebug, chkCurLogin, lblCurKey, txtCurKey, lblCurTok, txtCurTok);

        // --- Codex-specific panel ---
        var codexPanel = new View { X = 0, Y = 5, Width = Dim.Fill(), Height = 3, CanFocus = true, Visible = false };
        var chkCodexRc = new CheckBox { X = 0, Y = 0, Text = "Codex Remote Control" };
        var lblCodexPort = new Label { X = 0, Y = 1, Width = 18, Text = "Listen Port:" };
        var txtCodexPort = new TextField { X = 18, Y = 1, Width = 10 };
        var chkCodexWt = new CheckBox { X = 0, Y = 2, Text = "Use Local Git Worktree" };
        codexPanel.Add(chkCodexRc, lblCodexPort, txtCodexPort, chkCodexWt);

        var lblExtra = new Label { X = 0, Y = 12, Width = 18, Text = "Extra Args:" };
        var txtExtra = new TextField { X = 18, Y = 12, Width = Dim.Fill(1) };
        TgClipboard.BindExtraPasteKeys(txtExtra);

        form.Add(lblName, txtName, lblDir, txtDir, btnBrowseDir, lblProduct, selProduct, chkEnabled, chkAutoStart,
                 claudePanel, agPanel, cursorPanel, codexPanel, lblExtra, txtExtra);

        var btnSave = new Button { X = Pos.Right(leftFrame) + 1, Y = Pos.AnchorEnd(1), Text = "Save" };
        var btnRevert = new Button { X = Pos.Right(btnSave) + 2, Y = Pos.AnchorEnd(1), Text = "Revert" };

        void UpdatePreview()
        {
            try
            {
                var plan = ProductHost.Get(draft.ProductId).BuildLaunch(
                    draft,
                    state.Config,
                    new LaunchContext(draft.ContinuePrevious ? DateTimeOffset.UtcNow : null));
                lblPreview.Text = CliOutput.FormatCommand(plan.ExecutablePath, plan.Arguments);
            }
            catch (Exception ex)
            {
                lblPreview.Text = ex.Message;
            }
        }

        void UpdateProductPanels()
        {
            claudePanel.Visible = string.Equals(draft.ProductId, ProductIds.Claude, StringComparison.OrdinalIgnoreCase);
            agPanel.Visible = string.Equals(draft.ProductId, ProductIds.Antigravity, StringComparison.OrdinalIgnoreCase);
            cursorPanel.Visible = string.Equals(draft.ProductId, ProductIds.Cursor, StringComparison.OrdinalIgnoreCase);
            codexPanel.Visible = string.Equals(draft.ProductId, ProductIds.Codex, StringComparison.OrdinalIgnoreCase);
        }

        void LoadDraft(SessionConfig source)
        {
            suppressEvents = true;
            try
            {
                draft = source.Clone();
                form.Title = string.IsNullOrWhiteSpace(draft.Name) ? "New Session" : $"Edit: {draft.Name}";
                txtName.Text = draft.Name;
                txtDir.Text = draft.Directory;
                var pIdx = Array.FindIndex(productIds, id => string.Equals(id, draft.ProductId, StringComparison.OrdinalIgnoreCase));
                selProduct.Value = Math.Max(0, pIdx);

                chkEnabled.Value = draft.Enabled ? CheckState.Checked : CheckState.UnChecked;
                chkAutoStart.Value = draft.AutoStart ? CheckState.Checked : CheckState.UnChecked;

                // Claude
                selSpawn.Value = Math.Max(0, Array.IndexOf(spawnValues, draft.Spawn));
                btnPerm.Text = draft.PermissionMode.ToString();
                txtCap.Text = draft.Capacity.ToString(CultureInfo.InvariantCulture);
                chkPreCreate.Value = draft.CreateSessionInDir ? CheckState.Checked : CheckState.UnChecked;
                chkContinue.Value = draft.ContinuePrevious ? CheckState.Checked : CheckState.UnChecked;
                chkSandbox.Value = draft.Sandbox ? CheckState.Checked : CheckState.UnChecked;
                chkVerbose.Value = draft.Verbose ? CheckState.Checked : CheckState.UnChecked;
                txtModel.Text = draft.Model ?? "";
                txtSessionId.Text = draft.SessionId ?? "";

                // Antigravity
                txtAgMode.Text = draft.Antigravity.Mode ?? "";
                txtAgEffort.Text = draft.Antigravity.Effort ?? "";
                txtAgModel.Text = draft.Antigravity.Model ?? "";
                txtAgProject.Text = draft.Antigravity.Project ?? "";
                txtAgConv.Text = draft.Antigravity.ConversationId ?? "";
                chkAgContinue.Value = draft.Antigravity.ContinuePrevious ? CheckState.Checked : CheckState.UnChecked;
                chkAgSandbox.Value = draft.Antigravity.Sandbox ? CheckState.Checked : CheckState.UnChecked;
                chkAgSkipPerm.Value = draft.Antigravity.DangerouslySkipPermissions ? CheckState.Checked : CheckState.UnChecked;

                // Cursor
                chkCurVerbose.Value = draft.Cursor.Verbose ? CheckState.Checked : CheckState.UnChecked;
                chkCurDebug.Value = draft.Cursor.Debug ? CheckState.Checked : CheckState.UnChecked;
                chkCurLogin.Value = draft.Cursor.RunLoginInTerminal ? CheckState.Checked : CheckState.UnChecked;
                txtCurKey.Text = draft.Cursor.ApiKeyPath ?? "";
                txtCurTok.Text = draft.Cursor.AuthTokenFile ?? "";

                // Codex
                chkCodexRc.Value = draft.Codex.UseNativeRemoteControl ? CheckState.Checked : CheckState.UnChecked;
                txtCodexPort.Text = draft.Codex.Port.ToString(CultureInfo.InvariantCulture);
                chkCodexWt.Value = draft.Codex.UseLocalWorktree ? CheckState.Checked : CheckState.UnChecked;

                txtExtra.Text = draft.ExtraArgs;
                UpdateProductPanels();
                UpdatePreview();
            }
            finally
            {
                suppressEvents = false;
            }
        }

        void SyncAndPreview(Action apply)
        {
            if (suppressEvents) return;
            apply();
            UpdatePreview();
        }

        txtName.TextChanged += (_, _) => SyncAndPreview(() => draft.Name = txtName.Text ?? "");
        txtDir.TextChanged += (_, _) => SyncAndPreview(() => draft.Directory = txtDir.Text ?? "");
        btnBrowseDir.Accepting += (_, _) =>
        {
            var chosen = ShowDirectoryPickerDialog(app, txtDir.Text, state.Config.Theme.PresetName);
            if (!string.IsNullOrWhiteSpace(chosen))
            {
                txtDir.Text = chosen;
                SyncAndPreview(() => draft.Directory = chosen);
            }
        };
        selProduct.ValueChanged += (_, e) => SyncAndPreview(() =>
        {
            if (e.NewValue is { } idx && idx >= 0 && idx < productIds.Length)
            {
                draft.ProductId = productIds[idx];
                UpdateProductPanels();
            }
        });
        chkEnabled.ValueChanged += (_, e) => SyncAndPreview(() => draft.Enabled = e.NewValue == CheckState.Checked);
        chkAutoStart.ValueChanged += (_, e) => SyncAndPreview(() => draft.AutoStart = e.NewValue == CheckState.Checked);

        // Claude events
        selSpawn.ValueChanged += (_, e) => SyncAndPreview(() =>
        {
            if (e.NewValue is { } idx && idx >= 0 && idx < spawnValues.Length)
                draft.Spawn = spawnValues[idx];
        });
        btnPerm.Accepting += (_, _) =>
        {
            var chosen = ShowChoiceDialog(app, "Permission Mode", permValues.Select(v => v.ToString()).ToArray(), Array.IndexOf(permValues, draft.PermissionMode));
            if (chosen is { } idx)
            {
                draft.PermissionMode = permValues[idx];
                btnPerm.Text = draft.PermissionMode.ToString();
                UpdatePreview();
            }
        };
        txtCap.TextChanged += (_, _) => SyncAndPreview(() => { if (int.TryParse(txtCap.Text, out var n)) draft.Capacity = Math.Clamp(n, 1, 32); });
        chkPreCreate.ValueChanged += (_, e) => SyncAndPreview(() => draft.CreateSessionInDir = e.NewValue == CheckState.Checked);
        chkContinue.ValueChanged += (_, e) => SyncAndPreview(() => draft.ContinuePrevious = e.NewValue == CheckState.Checked);
        chkSandbox.ValueChanged += (_, e) => SyncAndPreview(() => draft.Sandbox = e.NewValue == CheckState.Checked);
        chkVerbose.ValueChanged += (_, e) => SyncAndPreview(() => draft.Verbose = e.NewValue == CheckState.Checked);
        txtModel.TextChanged += (_, _) => SyncAndPreview(() => draft.Model = NullIfBlank(txtModel.Text));
        txtSessionId.TextChanged += (_, _) => SyncAndPreview(() => draft.SessionId = NullIfBlank(txtSessionId.Text));

        // Antigravity events
        txtAgMode.TextChanged += (_, _) => SyncAndPreview(() => draft.Antigravity.Mode = NullIfBlank(txtAgMode.Text));
        txtAgEffort.TextChanged += (_, _) => SyncAndPreview(() => draft.Antigravity.Effort = NullIfBlank(txtAgEffort.Text));
        txtAgModel.TextChanged += (_, _) => SyncAndPreview(() => draft.Antigravity.Model = NullIfBlank(txtAgModel.Text));
        txtAgProject.TextChanged += (_, _) => SyncAndPreview(() => draft.Antigravity.Project = NullIfBlank(txtAgProject.Text));
        txtAgConv.TextChanged += (_, _) => SyncAndPreview(() => draft.Antigravity.ConversationId = NullIfBlank(txtAgConv.Text));
        chkAgContinue.ValueChanged += (_, e) => SyncAndPreview(() => draft.Antigravity.ContinuePrevious = e.NewValue == CheckState.Checked);
        chkAgSandbox.ValueChanged += (_, e) => SyncAndPreview(() => draft.Antigravity.Sandbox = e.NewValue == CheckState.Checked);
        chkAgSkipPerm.ValueChanged += (_, e) => SyncAndPreview(() => draft.Antigravity.DangerouslySkipPermissions = e.NewValue == CheckState.Checked);

        // Cursor events
        chkCurVerbose.ValueChanged += (_, e) => SyncAndPreview(() => draft.Cursor.Verbose = e.NewValue == CheckState.Checked);
        chkCurDebug.ValueChanged += (_, e) => SyncAndPreview(() => draft.Cursor.Debug = e.NewValue == CheckState.Checked);
        chkCurLogin.ValueChanged += (_, e) => SyncAndPreview(() => draft.Cursor.RunLoginInTerminal = e.NewValue == CheckState.Checked);
        txtCurKey.TextChanged += (_, _) => SyncAndPreview(() => draft.Cursor.ApiKeyPath = NullIfBlank(txtCurKey.Text));
        txtCurTok.TextChanged += (_, _) => SyncAndPreview(() => draft.Cursor.AuthTokenFile = NullIfBlank(txtCurTok.Text));

        // Codex events
        chkCodexRc.ValueChanged += (_, e) => SyncAndPreview(() => draft.Codex.UseNativeRemoteControl = e.NewValue == CheckState.Checked);
        txtCodexPort.TextChanged += (_, _) => SyncAndPreview(() => { if (int.TryParse(txtCodexPort.Text, out var p)) draft.Codex.Port = p; });
        chkCodexWt.ValueChanged += (_, e) => SyncAndPreview(() => draft.Codex.UseLocalWorktree = e.NewValue == CheckState.Checked);

        txtExtra.TextChanged += (_, _) => SyncAndPreview(() => draft.ExtraArgs = txtExtra.Text ?? "");

        void Refresh()
        {
            var sel = list.SelectedItem ?? 0;
            items.Clear();
            foreach (var s in state.Config.Sessions)
                items.Add($"{(s.Enabled ? "●" : "○")} {s.Name}");
            if (items.Count > 0)
            {
                var clamped = Math.Clamp(sel, 0, items.Count - 1);
                list.SelectedItem = clamped;
                LoadDraft(state.Config.Sessions[clamped]);
            }
            else
            {
                LoadDraft(new SessionConfig { Name = "New Session", Directory = Environment.CurrentDirectory });
            }
        }

        list.ValueChanged += (_, e) =>
        {
            if (e.NewValue is { } idx && idx >= 0 && idx < state.Config.Sessions.Count)
                LoadDraft(state.Config.Sessions[idx]);
        };

        btnNew.Accepting += (_, _) =>
        {
            LoadDraft(new SessionConfig { Name = "New Session", Directory = Environment.CurrentDirectory });
            txtName.SetFocus();
        };

        btnRevert.Accepting += (_, _) =>
        {
            var idx = list.SelectedItem ?? 0;
            if (idx >= 0 && idx < state.Config.Sessions.Count)
                LoadDraft(state.Config.Sessions[idx]);
        };

        btnSave.Accepting += (_, _) =>
        {
            var toSave = draft.Clone();
            _ = Task.Run(async () =>
            {
                try
                {
                    var saved = await state.Api.UpsertSessionAsync(toSave);
                    state.Config = await state.Api.GetConfigAsync();
                    app.Invoke(() =>
                    {
                        Refresh();
                        var idx = state.Config.Sessions.FindIndex(s => string.Equals(s.Id, saved.Id, StringComparison.OrdinalIgnoreCase));
                        if (idx >= 0) list.SelectedItem = idx;
                        MessageBox.Query(app, "Saved", $"Session '{saved.Name}' saved.", "OK");
                    });
                }
                catch (Exception ex)
                {
                    app.Invoke(() => MessageBox.ErrorQuery(app, "Save Failed", ex.Message, "OK"));
                }
            });
        };

        btnDelete.Accepting += (_, _) =>
        {
            var idx = list.SelectedItem ?? 0;
            if (idx < 0 || idx >= state.Config.Sessions.Count) return;
            var target = state.Config.Sessions[idx];
            if (MessageBox.Query(app, "Delete Session", $"Remove '{target.Name}'?", "Yes", "No") == 0)
            {
                _ = Task.Run(async () =>
                {
                    await state.Api.DeleteSessionAsync(target.Id);
                    state.Config = await state.Api.GetConfigAsync();
                    app.Invoke(Refresh);
                });
            }
        };

        root.Add(leftFrame, btnNew, btnDelete, form, previewFrame, btnSave, btnRevert);
        Refresh();
        return new TgTabHandle(root, Refresh);
    }

    public static TgTabHandle CreateSettingsTab(IApplication app, TgSharedState state)
    {
        var root = new View { Width = Dim.Fill(), Height = Dim.Fill(), CanFocus = true };
        var subTabs = new Tabs { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(2), CanFocus = true };
        var btnSave = new Button { X = 1, Y = Pos.AnchorEnd(1), Text = "Save Settings" };
        var btnRevert = new Button { X = Pos.Right(btnSave) + 2, Y = Pos.AnchorEnd(1), Text = "Revert" };

        var suppressEvents = false;
        AppConfig draft = state.Config.Clone();

        // --- Sub-tab 1: General ---
        var generalView = new View { Title = "General", Width = Dim.Fill(), Height = Dim.Fill(), CanFocus = true };
        var txtInit = AddLabeledField(generalView, 0, "Backoff Initial (s):", 28, 12);
        var txtMax = AddLabeledField(generalView, 1, "Backoff Max (s):", 28, 12);
        var txtMult = AddLabeledField(generalView, 2, "Backoff Multiplier:", 28, 12);
        var txtHealthy = AddLabeledField(generalView, 3, "Reset Healthy After (s):", 28, 12);
        var txtRestarts = AddLabeledField(generalView, 4, "Max Restarts (0=forever):", 28, 12);
        var txtGrace = AddLabeledField(generalView, 5, "Graceful Stop Wait (s):", 28, 12);
        var txtHealth = AddLabeledField(generalView, 6, "Health Check Interval (s):", 28, 12);
        var txtTail = AddLabeledField(generalView, 7, "Log Tail Lines:", 28, 12);
        var txtLogMb = AddLabeledField(generalView, 8, "Log Max Size (MB):", 28, 12);
        var chkPty = new CheckBox { X = 1, Y = 10, Text = "Use Pseudo Console (PTY)" };
        generalView.Add(chkPty);

        // --- Sub-tab 2: Products ---
        var productsView = new View { Title = "Products", Width = Dim.Fill(), Height = Dim.Fill(), CanFocus = true };
        var cliSources = Enum.GetValues<CliSource>();
        var productControls = new List<(IAgentProduct Product, OptionSelector Source, TextField Path, Label Resolved)>();
        var py = 0;
        foreach (var prod in ProductHost.All)
        {
            var lbl = new Label { X = 1, Y = py, Width = 20, Text = $"{prod.DisplayName}:" };
            var sel = new OptionSelector
            {
                X = 21,
                Y = py,
                Orientation = Orientation.Horizontal,
                Labels = cliSources.Select(s => s.ToString()).ToArray()
            };
            var lblPath = new Label { X = 1, Y = py + 1, Width = 20, Text = "  Custom Path:" };
            var txtPath = new PathTextField { X = 21, Y = py + 1, Width = Dim.Fill(2) };
            var lblRes = new Label { X = 1, Y = py + 2, Width = Dim.Fill(2), Text = "  Resolved: -" };
            productsView.Add(lbl, sel, lblPath, txtPath, lblRes);
            productControls.Add((prod, sel, txtPath, lblRes));
            py += 4;
        }
        var chkTrackEnv = new CheckBox { X = 1, Y = py, Text = "Claude Track Environments" };
        productsView.Add(chkTrackEnv);

        // --- Sub-tab 3: Theme & Paths ---
        var themeView = new View { Title = "Theme & Paths", Width = Dim.Fill(), Height = Dim.Fill(), CanFocus = true };
        var lblTheme = new Label { X = 1, Y = 0, Width = 18, Text = "Theme Preset:" };
        var selTheme = new OptionSelector
        {
            X = 19,
            Y = 0,
            Orientation = Orientation.Horizontal,
            Labels = TgTheme.Presets
        };
        var cachedConfigPath = new ConfigStore().Path;
        var lblCfg = new Label { X = 1, Y = 2, Width = Dim.Fill(2), Text = $"Config File:   {cachedConfigPath}" };
        var lblLog = new Label { X = 1, Y = 3, Width = Dim.Fill(2), Text = $"Log Directory: {ConfigStore.LogDirectory}" };
        themeView.Add(lblTheme, selTheme, lblCfg, lblLog);

        subTabs.Add(generalView, productsView, themeView);
        subTabs.Value = generalView;

        void LoadDraft(AppConfig source)
        {
            suppressEvents = true;
            try
            {
                draft = source.Clone();
                txtInit.Text = draft.Backoff.InitialSeconds.ToString(CultureInfo.InvariantCulture);
                txtMax.Text = draft.Backoff.MaxSeconds.ToString(CultureInfo.InvariantCulture);
                txtMult.Text = draft.Backoff.Multiplier.ToString(CultureInfo.InvariantCulture);
                txtHealthy.Text = draft.Backoff.ResetAfterHealthySeconds.ToString(CultureInfo.InvariantCulture);
                txtRestarts.Text = draft.Backoff.MaxRestarts.ToString(CultureInfo.InvariantCulture);
                txtGrace.Text = draft.GracefulStopSeconds.ToString(CultureInfo.InvariantCulture);
                txtHealth.Text = draft.HealthCheckSeconds.ToString(CultureInfo.InvariantCulture);
                txtTail.Text = draft.LogTailLines.ToString(CultureInfo.InvariantCulture);
                txtLogMb.Text = draft.LogMaxSizeMb.ToString(CultureInfo.InvariantCulture);
                chkPty.Value = draft.UsePseudoConsole ? CheckState.Checked : CheckState.UnChecked;

                foreach (var (prod, sel, txtPath, lblRes) in productControls)
                {
                    var ps = draft.Products.ForProduct(prod.Id)!;
                    sel.Value = Math.Max(0, Array.IndexOf(cliSources, ps.EffectiveSource));
                    txtPath.Text = ps.Path ?? "";
                    lblRes.Text = $"  Resolved: {prod.ResolveExecutable(draft) ?? "(not found)"}";
                }
                chkTrackEnv.Value = draft.Products.Claude.TrackEnvironments ? CheckState.Checked : CheckState.UnChecked;

                selTheme.Value = Math.Max(0, Array.FindIndex(TgTheme.Presets, p => string.Equals(p, draft.Theme.PresetName, StringComparison.OrdinalIgnoreCase)));
            }
            finally
            {
                suppressEvents = false;
            }
        }

        txtInit.TextChanged += (_, _) => { if (!suppressEvents && int.TryParse(txtInit.Text, out var v)) draft.Backoff.InitialSeconds = v; };
        txtMax.TextChanged += (_, _) => { if (!suppressEvents && int.TryParse(txtMax.Text, out var v)) draft.Backoff.MaxSeconds = v; };
        txtMult.TextChanged += (_, _) => { if (!suppressEvents && double.TryParse(txtMult.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) draft.Backoff.Multiplier = v; };
        txtHealthy.TextChanged += (_, _) => { if (!suppressEvents && int.TryParse(txtHealthy.Text, out var v)) draft.Backoff.ResetAfterHealthySeconds = v; };
        txtRestarts.TextChanged += (_, _) => { if (!suppressEvents && int.TryParse(txtRestarts.Text, out var v)) draft.Backoff.MaxRestarts = v; };
        txtGrace.TextChanged += (_, _) => { if (!suppressEvents && int.TryParse(txtGrace.Text, out var v)) draft.GracefulStopSeconds = v; };
        txtHealth.TextChanged += (_, _) => { if (!suppressEvents && int.TryParse(txtHealth.Text, out var v)) draft.HealthCheckSeconds = v; };
        txtTail.TextChanged += (_, _) => { if (!suppressEvents && int.TryParse(txtTail.Text, out var v)) draft.LogTailLines = v; };
        txtLogMb.TextChanged += (_, _) => { if (!suppressEvents && int.TryParse(txtLogMb.Text, out var v)) draft.LogMaxSizeMb = v; };
        chkPty.ValueChanged += (_, e) => { if (!suppressEvents) draft.UsePseudoConsole = e.NewValue == CheckState.Checked; };

        foreach (var (prod, sel, txtPath, lblRes) in productControls)
        {
            sel.ValueChanged += (_, e) =>
            {
                if (suppressEvents || e.NewValue is not { } idx || idx < 0 || idx >= cliSources.Length) return;
                draft.Products.ForProduct(prod.Id)!.Source = cliSources[idx];
                lblRes.Text = $"  Resolved: {prod.ResolveExecutable(draft) ?? "(not found)"}";
            };
            txtPath.TextChanged += (_, _) =>
            {
                if (suppressEvents) return;
                draft.Products.ForProduct(prod.Id)!.Path = NullIfBlank(txtPath.Text);
            };
        }
        chkTrackEnv.ValueChanged += (_, e) => { if (!suppressEvents) draft.Products.Claude.TrackEnvironments = e.NewValue == CheckState.Checked; };
        selTheme.ValueChanged += (_, e) =>
        {
            if (!suppressEvents && e.NewValue is { } idx && idx >= 0 && idx < TgTheme.Presets.Length)
            {
                draft.Theme.PresetName = TgTheme.Presets[idx];
                state.ApplyTheme?.Invoke(draft.Theme.PresetName);
            }
        };

        void Refresh() => LoadDraft(state.Config);

        btnRevert.Accepting += (_, _) =>
        {
            Refresh();
            state.ApplyTheme?.Invoke(state.Config.Theme.PresetName);
        };
        btnSave.Accepting += (_, _) =>
        {
            var toSave = draft.Clone();
            _ = Task.Run(async () =>
            {
                try
                {
                    await state.Api.SaveSettingsAsync(toSave);
                    state.Config = await state.Api.GetConfigAsync();
                    app.Invoke(() =>
                    {
                        Refresh();
                        state.ApplyTheme?.Invoke(state.Config.Theme.PresetName);
                        MessageBox.Query(app, "Saved", "Settings saved.", "OK");
                    });
                }
                catch (Exception ex)
                {
                    app.Invoke(() => MessageBox.ErrorQuery(app, "Save Failed", ex.Message, "OK"));
                }
            });
        };

        root.Add(subTabs, btnSave, btnRevert);
        Refresh();
        return new TgTabHandle(root, Refresh);
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static TextField AddLabeledField(View parent, int row, string label, int fieldX, int width)
    {
        var lbl = new Label { X = 1, Y = row, Width = fieldX - 1, Text = label };
        var txt = new TextField { X = fieldX, Y = row, Width = width };
        parent.Add(lbl, txt);
        return txt;
    }

    private static string? ShowDirectoryPickerDialog(IApplication app, string? initialDirectory, string? themePreset)
    {
        var startDir = !string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory)
            ? initialDirectory
            : Environment.CurrentDirectory;

        using var dlg = new OpenDialog
        {
            Title = "Select Directory",
            OpenMode = OpenMode.Directory,
            AllowsMultipleSelection = false,
            MustExist = true,
            Path = startDir
        };
        TgTheme.Apply(dlg, themePreset);
        app.Run(dlg);

        if (dlg.Canceled)
            return null;

        var selected = dlg.Path;
        if (string.IsNullOrWhiteSpace(selected))
            selected = dlg.FilePaths?.FirstOrDefault();

        return string.IsNullOrWhiteSpace(selected) ? null : selected;
    }

    private static int? ShowChoiceDialog(IApplication app, string title, string[] options, int currentIndex)
    {
        int? result = null;
        var dlg = new Dialog
        {
            Title = title,
            Width = 40,
            Height = Math.Min(16, options.Length + 6)
        };
        var items = new ObservableCollection<string>(options);
        var list = new ListView
        {
            X = 1,
            Y = 0,
            Width = Dim.Fill(1),
            Height = Dim.Fill(2),
            Source = new ListWrapper<string>(items),
            SelectedItem = Math.Clamp(currentIndex, 0, Math.Max(0, options.Length - 1))
        };
        var ok = new Button { Text = "OK", IsDefault = true };
        var cancel = new Button { Text = "Cancel" };
        ok.Accepting += (_, _) => { result = list.SelectedItem; app.RequestStop(); };
        cancel.Accepting += (_, _) => { result = null; app.RequestStop(); };
        dlg.Add(list);
        dlg.AddButton(ok);
        dlg.AddButton(cancel);
        app.Run(dlg);
        dlg.Dispose();
        return result;
    }
}
