using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using UnicornOne.Workbook;
using System.Windows.Forms;
using System.Drawing;

namespace AlGaNLinearCompositionRamp
{
    public sealed class LinearCompositionRampPlugin :
            IWorkbookPlugin,
            IWorkbookController,
            IDisposable
    {
        private IWorkbookHost _host;
        private CancellationTokenSource _cts;
        private int _hasRun;

        // Default values
        private string AlSource = "Al2";
        private double AlStart = 0.05;
        private double AlEnd = 0.50;
        private double ThicknessNm = 100.0;
        private int Steps = 500;
        private double NitrogenFlux = 7.0; // default nm/min

        private const double Beta = 36996.0; // K
        private const double A = 1.781e11;

        private BindingList<RampStep> _rampPlan;

        public string Name => "LinearCompositionRamp";
        public string Version => "1.1";

        // ------------------------
        // Initialize plugin
        // ------------------------
        public void Initialize(string jsonConfig, IWorkbookHost host)
        {
            _host = host;
            _cts = new CancellationTokenSource();

            // Parse JSON config
            if (!string.IsNullOrWhiteSpace(jsonConfig))
            {
                try
                {
                    var config = System.Text.Json.JsonSerializer.Deserialize<UserConfig>(jsonConfig);

                    if (config != null)
                    {
                        AlSource = config.AlSource;
                        AlStart = config.InitialAl;
                        AlEnd = config.FinalAl;
                        ThicknessNm = config.Thickness;
                        Steps = config.Steps;

                        if (config.NitrogenFlux > 0)
                            NitrogenFlux = config.NitrogenFlux;
                    }
                }
                catch (Exception ex)
                {
                    _host.AppendLog("Plugin", "Warning", $"Failed to parse config: {ex.Message}");
                }
            }

            _host.AppendLog("Plugin", "Info",
                $"LinearCompositionRamp v{Version} initialized: AlStart={AlStart}, AlEnd={AlEnd}, Thickness={ThicknessNm}, Steps={Steps}, NFlux={NitrogenFlux}");
        }

        // ------------------------
        // Build UI (optional)
        // ------------------------
        public void BuildUI()
        {

            var panel = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(12)
            };

            _host.Theme.ApplyBaseStyles(panel);

            var dgv = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AutoGenerateColumns = true,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                BackgroundColor = _host.Theme.Back,
                ForeColor = _host.Theme.Fore,
            };
            ApplyTheme(dgv);

            var title = new Label
            {
                Dock = DockStyle.Top,
                Text = "Linear Composition Ramp (AlGaN)",
                Font = new Font("Segoe UI", 11, FontStyle.Bold),
                Padding = new Padding(0, 0, 0, 8),
                AutoSize = true
            };

            var summary = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Text =
                    $"Thickness: {ThicknessNm} nm\n" +
                    $"Al: {AlStart:P1} → {AlEnd:P1}\n" +
                    $"Growth rate: {NitrogenFlux} nm/min",
                Padding = new Padding(0, 0, 0, 12)
            };

            panel.Controls.Add(dgv);
            panel.Controls.Add(summary);
            panel.Controls.Add(title);

            _host.AddMenuButton("Run Ramp", () => Run());
            _host.AddMenuButton("Cancel", () => RequestCancel());

            _host.AddWidget(panel, "Main");

            // Build ramp plan *after* UI exists
            _rampPlan = BuildRampPlan();
            dgv.DataSource = _rampPlan;
        }

        public void OnShown() { }
        public void OnHidden() { }

        // ------------------------
        // IWorkbookController
        // ------------------------
        public void Run()
        {
            if (Interlocked.Exchange(ref _hasRun, 1) == 1)
                return;

     
            _ = RunRampAsync();
        }

        public void RequestCancel()
        {
            _host.AppendLog("Plugin", "Warning", "Ramp cancellation requested");
            _cts.Cancel();
        }

        // ------------------------
        // Core ramp logic
        // ------------------------
        private async Task RunRampAsync()
        {
            try
            {

                await ConfirmStartingValue();

                double totalTimeSec = (ThicknessNm / NitrogenFlux) * 60.0; // total growth time in seconds
                double dt = totalTimeSec / Steps;

                _host.AppendLog("Ramp", "Info", $"Starting ramp: total time {totalTimeSec:F1}s, steps={Steps}");

                for (int i = 0; i < Steps; i++)
                {
                    _cts.Token.ThrowIfCancellationRequested();

                    var step = _rampPlan[i];
                    double.TryParse(step.TemperatureC, out double T_C);

                    _host.SetStatus(
                        $"Step {step.Step}/{_rampPlan.Count}: " +
                        $"Al={step.AlFraction:F3}, Temp={step.TemperatureC:F1} °C");

                    _host.AppendLog("Ramp", "Info",
                        $"Step {step.Step}: Al={step.AlFraction:F3}, Temp={step.TemperatureC:F1} °C");

                    // execute the ramp!
                    RampSource(i, T_C, dt);
        
                    await Task.Delay(TimeSpan.FromSeconds(dt), _cts.Token);

                    // No need to calculate everything again, it is already in the rampPlan

                    //double tSec = i * dt;

                    //// x(t) = InitialAl + ((FinalAl - InitialAl)/TotalTime) * t
                    //double x_t = AlStart + ((AlEnd - AlStart) / totalTimeSec) * tSec;

                    //// Temperature formula (Kelvin -> Celsius)
                    //double T_K = Beta / (Math.Log(A) - Math.Log(x_t));
                    //double T_C = T_K - 273.15;

                    //_host.SetStatus($"Step {i + 1}/{Steps}: Al={x_t:F3}, Temp={T_C:F1} °C");
                    //_host.AppendLog("Ramp", "Info", $"Step {i + 1}: Al={x_t:F3}, Temp={T_C:F1} °C");

                    //RampSourcesForFraction(i, T_C, x_t);

                    //await Task.Delay(TimeSpan.FromSeconds(step.TimeSec), _cts.Token);
                }

                _host.SetStatus("Ramp completed");
                _host.AppendLog("Ramp", "Info", "Ramp finished successfully");
            }
            catch (OperationCanceledException)
            {
                _host.SetStatus("Ramp cancelled");
                _host.AppendLog("Ramp", "Warning", "Ramp cancelled");
            }
            catch (Exception ex)
            {
                _host.AppendLog("Ramp", "Error", ex.Message);
                throw;
            }
        }

        // ------------------------
        // Build ramp plan for optional display/logging
        // ------------------------
        private BindingList<RampStep> BuildRampPlan()
        {
            double totalTimeSec = (ThicknessNm / NitrogenFlux) * 60.0;
            double dt = totalTimeSec / Steps;

            var list = new BindingList<RampStep>();

            for (int i = 0; i < Steps; i++)
            {
                double tSec = i * dt;
                double x_t = AlStart + ((AlEnd - AlStart) / totalTimeSec) * tSec;
                double T_C = (Beta / (Math.Log(A) - Math.Log(x_t))) - 273.15;

                list.Add(new RampStep
                {
                    Step = i + 1,
                    TimeSec = $"{tSec:F1}",
                    AlFraction = $"{x_t:F3}",
                    TemperatureC = $"{T_C:F1}"
                });
            }

            return list;
        }

        private async Task ConfirmStartingValue()
        {
            // Get the
            double.TryParse(_rampPlan[0].TemperatureC, out double T_C);
            _host.ExecuteCommand(($"Ramp(M1.{AlSource}.Cell, {T_C:F1}, {0.333})"));
            await Task.Delay(5000);
            await _host.WaitRampEndAsync(_cts.Token, AlSource);

        }

        private void RampSource(int i, double T_C, double x_t)
        {

            double rampRate_Min = 0.017;
            double rampRate_Max = 0.5;
            double rampRate = 0.333; // set to a good default rate


            var step = _rampPlan[i];  
            if (i != 0) {
                double.TryParse(_rampPlan[i].TemperatureC, out double T1);
                double.TryParse(_rampPlan[i - 1].TemperatureC, out double T2);
                double deltaT = Math.Abs(T1 - T2);
                rampRate = deltaT / x_t;
            }
            else if (_rampPlan.Count > 1) {
                double.TryParse(_rampPlan[0].TemperatureC, out double T1);
                double.TryParse(_rampPlan[1].TemperatureC, out double T2);
                double deltaT = Math.Abs(T1 - T2);
                 rampRate = deltaT / x_t;  
            }

            // sanity check any clamp the rate...
            if (rampRate < rampRate_Min) rampRate = rampRate_Min;
            if (rampRate > rampRate_Max) rampRate = rampRate_Max;
  
            // Ramp to the starting temperatures based on the required fluxes
            _host.ExecuteCommand($"Ramp(M1.{AlSource}.Cell, {T_C:F1}, {rampRate:F3})");

        }

        private void ApplyTheme(DataGridView dgv)
        {
            var t = _host.Theme;

            dgv.EnableHeadersVisualStyles = false;
            dgv.BorderStyle = BorderStyle.None;
            dgv.GridColor = t.Fore;

            dgv.BackgroundColor = t.Back;

            dgv.DefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = t.Back,
                ForeColor = t.Fore,
                SelectionBackColor = t.Accent,
                SelectionForeColor = t.Fore,
                //Font = t.Fore
            };

            dgv.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = t.Back,
                ForeColor = t.Fore
            };

            dgv.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = t.Back,
                ForeColor = t.Fore,
                SelectionBackColor = t.Back,
                SelectionForeColor = t.Fore,
                //Font = t.FontBold,
                Alignment = DataGridViewContentAlignment.MiddleLeft
            };

            dgv.RowHeadersDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = t.Back,
                ForeColor = t.Fore,
                SelectionBackColor = t.Back,
                SelectionForeColor = t.Fore
            };

            dgv.RowsDefaultCellStyle = dgv.DefaultCellStyle;

            dgv.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            dgv.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            dgv.RowHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;

            dgv.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            dgv.MultiSelect = false;
        }

        public void Dispose()
        {
            _cts?.Dispose();
        }

        // ------------------------
        // Helper classes
        // ------------------------
        private class UserConfig
        {
            public string AlSource { get; set; } = "Al2";
            public double InitialAl { get; set; } = 0.05;
            public double FinalAl { get; set; } = 0.5;
            public double Thickness { get; set; } = 100;
            public int Steps { get; set; } = 500;
            public double NitrogenFlux { get; set; } = 7.0;
        }

        private sealed class RampStep
        {
            public int Step { get; set; }
            public string TimeSec { get; set; }
            public string AlFraction { get; set; }
            public string TemperatureC { get; set; }
        }
    }
}
