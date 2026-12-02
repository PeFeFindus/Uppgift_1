using System.Diagnostics;

namespace CookieClickerBot;

public sealed class MainForm : Form
{
    private static readonly Color WindowColor = Color.FromArgb(17, 19, 25);
    private static readonly Color CardColor = Color.FromArgb(27, 30, 38);
    private static readonly Color InputColor = Color.FromArgb(21, 24, 31);
    private static readonly Color TextColor = Color.FromArgb(235, 237, 242);
    private static readonly Color MutedColor = Color.FromArgb(151, 158, 171);
    private static readonly Color AccentColor = Color.FromArgb(245, 184, 65);
    private static readonly Color GreenColor = Color.FromArgb(105, 207, 151);
    private static readonly Color RedColor = Color.FromArgb(235, 104, 104);

    private readonly Button _startButton = new() { Text = "Start bot" };
    private readonly Button _stopButton = new() { Text = "Stop", Enabled = false };
    private readonly Button _settingsButton = new() { Text = "Settings" };
    private readonly Button _clearLogButton = new() { Text = "Clear" };
    private readonly NumericUpDown _batchSizeInput = new()
    {
        Minimum = 1,
        Maximum = 1000,
        Value = 100,
        ThousandsSeparator = true
    };
    private readonly Label _statusLabel = new()
    {
        AutoSize = false,
        Text = "READY",
        TextAlign = ContentAlignment.MiddleRight,
        Width = 220
    };
    private readonly Label _clickCountLabel = CreateMetricValueLabel();
    private readonly Label _goldenCountLabel = CreateMetricValueLabel();
    private readonly Label _runtimeLabel = CreateMetricValueLabel();
    private readonly Label _recommendationLabel = new()
    {
        AutoSize = false,
        Text = "Waiting for game data...",
        TextAlign = ContentAlignment.MiddleLeft,
        Font = new Font("Segoe UI", 9F, FontStyle.Bold),
        ForeColor = TextColor,
        AutoEllipsis = true
    };
    private readonly Label _wrinklerCountdownLabel = new()
    {
        AutoSize = false,
        Text = "Auto-pop ETA: waiting for game data.",
        TextAlign = ContentAlignment.MiddleLeft,
        Font = new Font("Segoe UI", 8.5F),
        ForeColor = MutedColor,
        AutoEllipsis = true
    };
    private readonly TextBox _log = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.None,
        BackColor = InputColor,
        ForeColor = TextColor,
        Font = new Font("Consolas", 9F),
        MaxLength = 50000
    };
    private readonly ListBox _detectionResults = new()
    {
        Dock = DockStyle.Fill,
        BackColor = InputColor,
        ForeColor = TextColor,
        BorderStyle = BorderStyle.None,
        IntegralHeight = false,
        Font = new Font("Consolas", 8.5F)
    };

    private readonly CookieClickerAutomation _automation = new();
    private readonly BotLogger _logger = new();
    private readonly Stopwatch _stopwatch = new();
    private readonly System.Windows.Forms.Timer _runtimeTimer = new() { Interval = 250 };
    private BotSettings _settings = new();
    private WrinklerPopSettings _wrinklerPopSettings = WrinklerPopSettings.Default;
    private CancellationTokenSource? _cts;
    private Task? _botTask;
    private long _clickCount;
    private int _goldenCookieCount;
    private bool _allowClose;

    public MainForm()
    {
        _settings = BotSettingsStore.Load();
        _wrinklerPopSettings = _settings.WrinklerPop;
        _batchSizeInput.Value = _settings.ClicksPerBatch;

        Text = "Cookie Clicker Bot";
        MinimumSize = new Size(700, 620);
        Size = new Size(820, 720);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = WindowColor;
        ForeColor = TextColor;
        Font = new Font("Segoe UI", 9F);
        DoubleBuffered = true;

        StyleButton(_startButton, AccentColor, Color.FromArgb(30, 25, 16));
        StyleButton(_stopButton, Color.FromArgb(58, 43, 45), Color.FromArgb(255, 190, 190));
        StyleButton(_settingsButton, CardColor, MutedColor);
        StyleButton(_clearLogButton, CardColor, MutedColor);
        _batchSizeInput.BackColor = InputColor;
        _batchSizeInput.ForeColor = TextColor;
        _batchSizeInput.BorderStyle = BorderStyle.FixedSingle;
        _statusLabel.Font = new Font(Font, FontStyle.Bold);
        _statusLabel.ForeColor = GreenColor;

        TableLayoutPanel layout = CreateMainLayout();
        layout.Controls.Add(CreateHeader(), 0, 0);
        layout.Controls.Add(CreateControlsCard(), 0, 1);
        layout.Controls.Add(CreateMetrics(), 0, 2);
        layout.Controls.Add(CreateDetectionCard(), 0, 3);
        layout.Controls.Add(CreateRecommendationCard(), 0, 4);
        layout.Controls.Add(CreateLogHeader(), 0, 5);
        layout.Controls.Add(_log, 0, 6);
        layout.Controls.Add(CreateFooter(), 0, 7);
        Controls.Add(layout);

        _startButton.Click += StartButton_Click;
        _stopButton.Click += StopButton_Click;
        _settingsButton.Click += SettingsButton_Click;
        _clearLogButton.Click += (_, _) => _log.Clear();
        _runtimeTimer.Tick += (_, _) => UpdateRuntime();
        _logger.EntryWritten += entry => OnUi(() => AddLog(entry));
        _automation.StatusChanged += status => OnUi(() =>
        {
            SetStatus(status, status.StartsWith("Searching", StringComparison.OrdinalIgnoreCase)
                ? AccentColor
                : GreenColor);
            _logger.Info(status);
        });
        _automation.ClicksPerformed += count => OnUi(() =>
        {
            _clickCount += count;
            _clickCountLabel.Text = CookieNumberFormatter.Format(_clickCount);
        });
        _automation.CookieDetected += (id, type) => OnUi(() =>
        {
            _goldenCookieCount++;
            _goldenCountLabel.Text = CookieNumberFormatter.Format(_goldenCookieCount);
            AddDetectionResult($"{type} detected - ID {id}");
            _logger.Info($"{type} activated - ID {id}");
        });
        _automation.WrinklerDetected += id => OnUi(() =>
        {
            AddDetectionResult($"Wrinkler detected - ID {id}");
            _logger.Info($"Wrinkler detected - ID {id}");
        });
        _automation.ImageMatchesDetected += matches => OnUi(() =>
        {
            if (matches.Count == 0)
            {
                AddDetectionResult("Image scan: no template match");
                return;
            }

            foreach (ImageMatch match in matches)
            {
                AddDetectionResult(
                    $"Image match {match.Confidence:P0} at ({match.X}, {match.Y})"
                );
            }
        });
        _automation.WrinklersPopped += (count, payout) => OnUi(() =>
            _logger.Info($"Popped {CookieNumberFormatter.Format(count)} wrinkler(s) - payout " +
                $"{CookieNumberFormatter.Format(payout)} cookies"));
        _automation.PurchaseRecommendationChanged += recommendation => OnUi(() =>
            _recommendationLabel.Text = recommendation);
        _automation.WrinklerCountdownChanged += countdown => OnUi(() =>
            _wrinklerCountdownLabel.Text = countdown);

        FormClosing += MainForm_FormClosing;
        FormClosed += (_, _) => _runtimeTimer.Dispose();
    }

    private static TableLayoutPanel CreateMainLayout()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 8,
            Padding = new Padding(24, 18, 24, 18),
            BackColor = WindowColor
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 128));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        return layout;
    }

    private Control CreateHeader()
    {
        var header = new Panel { Dock = DockStyle.Fill, BackColor = WindowColor };
        var accent = new Panel
        {
            BackColor = AccentColor,
            Location = new Point(0, 8),
            Size = new Size(4, 48)
        };
        var title = new Label
        {
            AutoSize = true,
            Text = "COOKIE CLICKER",
            Font = new Font("Segoe UI", 19F, FontStyle.Bold),
            ForeColor = TextColor,
            Location = new Point(16, 1)
        };
        var subtitle = new Label
        {
            AutoSize = true,
            Text = "AUTOMATION CONSOLE  /  FAST BATCHED CLICKING",
            Font = new Font("Segoe UI", 8F, FontStyle.Bold),
            ForeColor = MutedColor,
            Location = new Point(18, 42)
        };

        _statusLabel.Location = new Point(Width - 300, 12);
        header.Resize += (_, _) => _statusLabel.Location = new Point(
            header.ClientSize.Width - _statusLabel.Width,
            12);
        header.Controls.Add(accent);
        header.Controls.Add(title);
        header.Controls.Add(subtitle);
        header.Controls.Add(_statusLabel);
        return header;
    }

    private Control CreateControlsCard()
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = CardColor,
            Padding = new Padding(16)
        };
        var heading = new Label
        {
            AutoSize = true,
            Text = "BOT CONTROL",
            Font = new Font("Segoe UI", 8F, FontStyle.Bold),
            ForeColor = MutedColor,
            Location = new Point(16, 12)
        };
        var controls = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 68,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(0, 9, 0, 0),
            BackColor = CardColor
        };

        _startButton.Size = new Size(116, 42);
        _startButton.Margin = new Padding(0, 3, 10, 0);
        _stopButton.Size = new Size(94, 42);
        _stopButton.Margin = new Padding(0, 3, 24, 0);
        _settingsButton.Size = new Size(94, 42);
        _settingsButton.Margin = new Padding(0, 3, 16, 0);

        var batchPanel = new Panel
        {
            Size = new Size(170, 52),
            Margin = new Padding(0, 0, 0, 0),
            BackColor = CardColor
        };
        var batchLabel = new Label
        {
            AutoSize = true,
            Text = "CLICKS PER BATCH",
            Font = new Font("Segoe UI", 7.5F, FontStyle.Bold),
            ForeColor = MutedColor,
            Location = new Point(0, 0)
        };
        _batchSizeInput.Location = new Point(0, 22);
        _batchSizeInput.Size = new Size(118, 24);
        batchPanel.Controls.Add(batchLabel);
        batchPanel.Controls.Add(_batchSizeInput);

        controls.Controls.Add(_startButton);
        controls.Controls.Add(_stopButton);
        controls.Controls.Add(batchPanel);
        controls.Controls.Add(_settingsButton);
        card.Controls.Add(heading);
        card.Controls.Add(controls);
        return card;
    }

    private void SettingsButton_Click(object? sender, EventArgs e)
    {
        using Form dialog = new()
        {
            Text = "Wrinkler popping settings",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(430, 340),
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = WindowColor,
            ForeColor = TextColor,
            Font = Font
        };
        Label modeLabel = new()
        {
            AutoSize = true,
            Text = "AUTO-POP MODE",
            Font = new Font(Font, FontStyle.Bold),
            ForeColor = MutedColor,
            Location = new Point(20, 16)
        };
        ComboBox mode = new()
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = InputColor,
            ForeColor = TextColor,
            Location = new Point(20, 40),
            Size = new Size(390, 28)
        };
        mode.Items.AddRange(new object[]
        {
            "When payout can afford the next ROI suggestion",
            "After each wrinkler has been attached for a time",
            "Never auto-pop"
        });
        mode.SelectedIndex = (int)_wrinklerPopSettings.Mode;

        Label minutesLabel = new()
        {
            AutoSize = true,
            Text = "ATTACHED TIME LIMIT",
            Font = new Font(Font, FontStyle.Bold),
            ForeColor = MutedColor,
            Location = new Point(20, 83)
        };
        ComboBox minutes = new()
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = InputColor,
            ForeColor = TextColor,
            Location = new Point(20, 107),
            Size = new Size(105, 28)
        };
        minutes.Items.AddRange(new object[] { 1, 5, 10, 15, 30 });
        minutes.SelectedItem = _wrinklerPopSettings.Minutes;
        minutes.Enabled = mode.SelectedIndex == (int)WrinklerPopMode.AfterMinutes;
        mode.SelectedIndexChanged += (_, _) =>
            minutes.Enabled = mode.SelectedIndex == (int)WrinklerPopMode.AfterMinutes;

        Label note = new()
        {
            AutoSize = true,
            Text = "Timer starts when a wrinkler attaches. Settings apply on the next start.",
            Font = new Font("Segoe UI", 8F),
            ForeColor = MutedColor,
            Location = new Point(20, 145)
        };
        CheckBox imageDiagnostics = new()
        {
            AutoSize = true,
            Text = "Enable optional screenshot template matching",
            Checked = _settings.ImageDiagnosticsEnabled,
            ForeColor = TextColor,
            Location = new Point(20, 174)
        };
        TextBox templatePath = new()
        {
            Text = _settings.ImageTemplatePath,
            BackColor = InputColor,
            ForeColor = TextColor,
            BorderStyle = BorderStyle.FixedSingle,
            Location = new Point(20, 200),
            Size = new Size(310, 26),
            Enabled = imageDiagnostics.Checked
        };
        Button browseTemplate = new()
        {
            Text = "Browse",
            Size = new Size(80, 26),
            Location = new Point(330, 200),
            Enabled = imageDiagnostics.Checked
        };
        StyleButton(browseTemplate, CardColor, MutedColor);
        browseTemplate.Click += (_, _) =>
        {
            using OpenFileDialog picker = new()
            {
                Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp|All files|*.*",
                CheckFileExists = true
            };
            if (picker.ShowDialog(dialog) == DialogResult.OK)
            {
                templatePath.Text = picker.FileName;
            }
        };
        Label thresholdLabel = new()
        {
            AutoSize = true,
            Text = "MATCH THRESHOLD",
            Font = new Font(Font, FontStyle.Bold),
            ForeColor = MutedColor,
            Location = new Point(20, 232)
        };
        NumericUpDown threshold = new()
        {
            Minimum = 0.00M,
            Maximum = 1.00M,
            Increment = 0.01M,
            DecimalPlaces = 2,
            Value = (decimal)_settings.ImageMatchThreshold,
            BackColor = InputColor,
            ForeColor = TextColor,
            Location = new Point(20, 255),
            Size = new Size(90, 25),
            Enabled = imageDiagnostics.Checked
        };
        Label intervalLabel = new()
        {
            AutoSize = true,
            Text = "CAPTURE EVERY (SECONDS)",
            Font = new Font(Font, FontStyle.Bold),
            ForeColor = MutedColor,
            Location = new Point(140, 232)
        };
        NumericUpDown captureInterval = new()
        {
            Minimum = 1,
            Maximum = 60,
            Value = _settings.ImageCaptureIntervalSeconds,
            BackColor = InputColor,
            ForeColor = TextColor,
            Location = new Point(140, 255),
            Size = new Size(90, 25),
            Enabled = imageDiagnostics.Checked
        };
        imageDiagnostics.CheckedChanged += (_, _) =>
        {
            templatePath.Enabled = imageDiagnostics.Checked;
            browseTemplate.Enabled = imageDiagnostics.Checked;
            threshold.Enabled = imageDiagnostics.Checked;
            captureInterval.Enabled = imageDiagnostics.Checked;
        };
        Button save = new()
        {
            Text = "Save",
            Size = new Size(90, 32),
            Location = new Point(220, 295)
        };
        Button cancel = new()
        {
            Text = "Cancel",
            DialogResult = DialogResult.Cancel,
            Size = new Size(90, 32),
            Location = new Point(320, 295)
        };
        StyleButton(save, AccentColor, Color.FromArgb(30, 25, 16));
        StyleButton(cancel, CardColor, MutedColor);
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;
        dialog.Controls.Add(modeLabel);
        dialog.Controls.Add(mode);
        dialog.Controls.Add(minutesLabel);
        dialog.Controls.Add(minutes);
        dialog.Controls.Add(note);
        dialog.Controls.Add(imageDiagnostics);
        dialog.Controls.Add(templatePath);
        dialog.Controls.Add(browseTemplate);
        dialog.Controls.Add(thresholdLabel);
        dialog.Controls.Add(threshold);
        dialog.Controls.Add(intervalLabel);
        dialog.Controls.Add(captureInterval);
        dialog.Controls.Add(save);
        dialog.Controls.Add(cancel);

        save.Click += (_, _) =>
        {
            if (mode.SelectedIndex < 0 ||
                minutes.SelectedItem is not int selectedMinutes ||
                (imageDiagnostics.Checked && string.IsNullOrWhiteSpace(templatePath.Text)))
            {
                MessageBox.Show(
                    dialog,
                    "Choose valid wrinkler settings and an image template if diagnostics are enabled.",
                    "Invalid settings",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning
                );
                return;
            }

            _wrinklerPopSettings = new WrinklerPopSettings(
                (WrinklerPopMode)mode.SelectedIndex,
                selectedMinutes
            );
            _settings = new BotSettings
            {
                ClicksPerBatch = (int)_batchSizeInput.Value,
                WrinklerPop = _wrinklerPopSettings,
                ImageDiagnosticsEnabled = imageDiagnostics.Checked,
                ImageTemplatePath = templatePath.Text.Trim(),
                ImageMatchThreshold = (double)threshold.Value,
                ImageCaptureIntervalSeconds = (int)captureInterval.Value
            };
            try
            {
                BotSettingsStore.Save(_settings);
                _logger.Info($"Settings saved to {BotSettingsStore.SettingsPath}");
                dialog.DialogResult = DialogResult.OK;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.Error("Could not save settings.", ex);
                MessageBox.Show(
                    dialog,
                    $"Could not save settings: {ex.Message}",
                    "Settings error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
            }
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            AddLog($"Wrinkler pop mode: {_wrinklerPopSettings.Mode}");
        }
    }

    private Control CreateRecommendationCard()
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = CardColor
        };
        var heading = new Label
        {
            AutoSize = true,
            Text = "BEST RETURN ON INVESTMENT",
            Font = new Font("Segoe UI", 8F, FontStyle.Bold),
            ForeColor = MutedColor,
            Location = new Point(14, 8)
        };

        _recommendationLabel.Location = new Point(14, 27);
        _recommendationLabel.Size = new Size(card.ClientSize.Width - 28, 22);
        _recommendationLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _wrinklerCountdownLabel.Location = new Point(14, 49);
        _wrinklerCountdownLabel.Size = new Size(card.ClientSize.Width - 28, 18);
        _wrinklerCountdownLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        card.Resize += (_, _) =>
        {
            _recommendationLabel.Width = card.ClientSize.Width - 28;
            _wrinklerCountdownLabel.Width = card.ClientSize.Width - 28;
        };
        card.Controls.Add(heading);
        card.Controls.Add(_recommendationLabel);
        card.Controls.Add(_wrinklerCountdownLabel);
        return card;
    }

    private Control CreateDetectionCard()
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = CardColor
        };
        var heading = new Label
        {
            AutoSize = true,
            Text = "DETECTION RESULTS",
            Font = new Font("Segoe UI", 8F, FontStyle.Bold),
            ForeColor = MutedColor,
            Location = new Point(12, 7)
        };
        _detectionResults.Location = new Point(12, 27);
        _detectionResults.Size = new Size(card.ClientSize.Width - 24, 50);
        _detectionResults.Anchor = AnchorStyles.Top | AnchorStyles.Left |
            AnchorStyles.Right | AnchorStyles.Bottom;
        card.Resize += (_, _) => _detectionResults.Width = card.ClientSize.Width - 24;
        _detectionResults.Items.Add("Waiting for detections...");
        card.Controls.Add(heading);
        card.Controls.Add(_detectionResults);
        return card;
    }

    private Control CreateMetrics()
    {
        var metrics = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = WindowColor,
            Margin = new Padding(0)
        };
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333F));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333F));
        metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.334F));
        metrics.Controls.Add(CreateMetricCard("TOTAL CLICKS", _clickCountLabel), 0, 0);
        metrics.Controls.Add(CreateMetricCard("SPECIAL SHIMMERS", _goldenCountLabel), 1, 0);
        metrics.Controls.Add(CreateMetricCard("SESSION TIME", _runtimeLabel), 2, 0);
        return metrics;
    }

    private Control CreateLogHeader()
    {
        var header = new Panel { Dock = DockStyle.Fill, BackColor = WindowColor };
        var title = new Label
        {
            AutoSize = true,
            Text = "ACTIVITY",
            Font = new Font("Segoe UI", 8F, FontStyle.Bold),
            ForeColor = MutedColor,
            Location = new Point(0, 10)
        };
        _clearLogButton.Size = new Size(74, 28);
        _clearLogButton.Location = new Point(Width - 120, 2);
        header.Resize += (_, _) => _clearLogButton.Location = new Point(
            header.ClientSize.Width - _clearLogButton.Width,
            2);
        header.Controls.Add(title);
        header.Controls.Add(_clearLogButton);
        return header;
    }

    private static Control CreateMetricCard(string title, Label value)
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = CardColor,
            Margin = new Padding(0, 0, 10, 0)
        };
        var caption = new Label
        {
            AutoSize = true,
            Text = title,
            Font = new Font("Segoe UI", 7.5F, FontStyle.Bold),
            ForeColor = MutedColor,
            Location = new Point(14, 12)
        };
        value.Location = new Point(14, 35);
        card.Controls.Add(caption);
        card.Controls.Add(value);
        return card;
    }

    private static Label CreateMetricValueLabel() => new()
    {
        AutoSize = true,
        Text = "0",
        Font = new Font("Segoe UI", 19F, FontStyle.Bold),
        ForeColor = TextColor
    };

    private static Control CreateFooter() => new Label
    {
        Dock = DockStyle.Fill,
        Text = "Opera must be open with remote debugging enabled on localhost:9222.",
        TextAlign = ContentAlignment.MiddleLeft,
        Font = new Font("Segoe UI", 8F),
        ForeColor = MutedColor,
        BackColor = WindowColor
    };

    private static void StyleButton(Button button, Color backColor, Color foreColor)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.BackColor = backColor;
        button.ForeColor = foreColor;
        button.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
        button.Cursor = Cursors.Hand;
    }

    private void StartButton_Click(object? sender, EventArgs e)
    {
        _settings.ClicksPerBatch = (int)_batchSizeInput.Value;
        _settings.WrinklerPop = _wrinklerPopSettings;
        try
        {
            BotSettingsStore.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Error("Could not save settings before starting.", ex);
        }

        _clickCount = 0;
        _goldenCookieCount = 0;
        _clickCountLabel.Text = "0";
        _goldenCountLabel.Text = "0";
        _detectionResults.Items.Clear();
        _detectionResults.Items.Add("Waiting for detections...");
        _stopwatch.Restart();
        _runtimeTimer.Start();
        _cts = new CancellationTokenSource();
        SetRunning(true);
        SetStatus("STARTING", AccentColor);
        _logger.Info("Starting bot.");
        _botTask = RunBotAsync(_cts.Token);
    }

    private async Task RunBotAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            await _automation.RunAsync(_settings, cancellationToken);
            SetStatus("STOPPED", MutedColor);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetStatus("STOPPED", MutedColor);
            _logger.Info("Bot stopped.");
        }
        catch (HttpRequestException ex)
        {
            SetStatus("CONNECTION FAILED", RedColor);
            _logger.Error("Could not connect to Opera.", ex);
        }
        catch (Exception ex)
        {
            SetStatus("ERROR", RedColor);
            _logger.Error("Bot failed.", ex);
        }
        finally
        {
            _stopwatch.Stop();
            _runtimeTimer.Stop();
            UpdateRuntime();
            _cts?.Dispose();
            _cts = null;
            _botTask = null;

            if (!IsDisposed)
            {
                SetRunning(false);
            }
        }
    }

    private void StopButton_Click(object? sender, EventArgs e)
    {
        _stopButton.Enabled = false;
        SetStatus("STOPPING", AccentColor);
        _cts?.Cancel();
    }

    private async void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_allowClose || _botTask is null)
        {
            return;
        }

        e.Cancel = true;
        _cts?.Cancel();
        try
        {
            await _botTask;
        }
        finally
        {
            _allowClose = true;
            Close();
        }
    }

    private void AddLog(string message)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() => AddLog(message));
            return;
        }

        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        string[] lines = _log.Lines;
        if (lines.Length > 300)
        {
            _log.Lines = lines[^300..];
        }

        _log.SelectionStart = _log.TextLength;
        _log.ScrollToCaret();
    }

    private void AddDetectionResult(string message)
    {
        if (_detectionResults.Items.Count > 0 &&
            string.Equals(
                _detectionResults.Items[0]?.ToString(),
                "Waiting for detections...",
                StringComparison.Ordinal
            ))
        {
            _detectionResults.Items.Clear();
        }

        _detectionResults.Items.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {message}");
        while (_detectionResults.Items.Count > 20)
        {
            _detectionResults.Items.RemoveAt(_detectionResults.Items.Count - 1);
        }
    }

    private void OnUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(action);
        }
        else
        {
            action();
        }
    }

    private void SetStatus(string status, Color color)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() => SetStatus(status, color));
            return;
        }

        _statusLabel.Text = status.ToUpperInvariant();
        _statusLabel.ForeColor = color;
    }

    private void SetRunning(bool isRunning)
    {
        _startButton.Enabled = !isRunning;
        _stopButton.Enabled = isRunning;
        _settingsButton.Enabled = !isRunning;
        _batchSizeInput.Enabled = !isRunning;
    }

    private void UpdateRuntime()
    {
        TimeSpan elapsed = _stopwatch.Elapsed;
        _runtimeLabel.Text = $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }
}
