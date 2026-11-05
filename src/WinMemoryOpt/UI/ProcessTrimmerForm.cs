using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using WinMemoryOpt.Core;
using WinMemoryOpt.Resources;

namespace WinMemoryOpt.UI
{
    public class ProcessTrimmerForm : Form
    {
        private Label lblInfo;
        private ListView listView;
        private Button btnRefresh;
        private Button btnTrim;
        private TableLayoutPanel mainLayout;
        private FlowLayoutPanel buttonLayout;

        private readonly Action _onManualOperation;
        private readonly Func<bool> _canStart;
        private CancellationTokenSource? _cancellation;
        private TaskCompletionSource<bool>? _finished;
        private bool _closeRequested;

        public ProcessTrimmerForm(Action onManualOperation, Func<bool> canStart)
        {
            _onManualOperation = onManualOperation;
            _canStart = canStart;
            Font = SystemFonts.MessageBoxFont;
            AutoScaleDimensions = new SizeF(8F, 16F);
            AutoScaleMode = AutoScaleMode.Font;

            Text = Strings.ResourceManager.GetString("TrimTitle");
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = false;
            ShowInTaskbar = true;
            Padding = new Padding(16);
            mainLayout = new TableLayoutPanel();
            mainLayout.Dock = DockStyle.Fill;
            mainLayout.ColumnCount = 1;
            mainLayout.RowCount = 3;
            mainLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            mainLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            lblInfo = new Label();
            lblInfo.Text = Strings.ResourceManager.GetString("TrimDesc");
            lblInfo.AutoSize = true;
            lblInfo.Dock = DockStyle.Top;
            lblInfo.Margin = new Padding(0, 0, 0, 12);

            listView = new ListView();
            listView.Dock = DockStyle.Fill;
            listView.View = View.Details;
            listView.FullRowSelect = true;
            listView.CheckBoxes = true;
            listView.Columns.Add("Process Name", 220);
            listView.Columns.Add("Memory (MB)", 120);
            listView.Columns.Add("PID", 90);
            listView.Margin = new Padding(0, 0, 0, 16);

            btnRefresh = new Button();
            btnRefresh.Text = Strings.ResourceManager.GetString("TrimRefresh");
            btnRefresh.AutoSize = true;
            btnRefresh.MinimumSize = new Size(110, 34);
            btnRefresh.Margin = new Padding(0, 0, 10, 0);

            btnTrim = new Button();
            btnTrim.Text = Strings.ResourceManager.GetString("TrimExecute");
            btnTrim.AutoSize = true;
            btnTrim.MinimumSize = new Size(110, 34);
            btnTrim.Margin = new Padding(0);

            buttonLayout = new FlowLayoutPanel();
            buttonLayout.FlowDirection = FlowDirection.RightToLeft;
            buttonLayout.AutoSize = true;
            buttonLayout.Dock = DockStyle.Fill;
            buttonLayout.Controls.Add(btnTrim);
            buttonLayout.Controls.Add(btnRefresh);

            mainLayout.Controls.Add(lblInfo, 0, 0);
            mainLayout.Controls.Add(listView, 0, 1);
            mainLayout.Controls.Add(buttonLayout, 0, 2);

            Controls.Add(mainLayout);

            btnRefresh.Click += (s, e) => ReloadProcessList();
            btnTrim.Click += BtnTrim_Click;
            FormClosing += (sender, args) => {
                if (_finished == null) return;
                args.Cancel = true;
                _closeRequested = true;
                RequestStop();
            };

            ReloadProcessList();

            // Dynamic layout calculation based on contents and fonts
            int titleWidth;
            using (Graphics g = CreateGraphics())
            {
                titleWidth = (int)g.MeasureString(Text, SystemFonts.CaptionFont).Width + 120; // 120 for icon and control box
            }
            
            int listViewWidth = 220 + 120 + 90 + 50; // Sum of columns + scrollbar/borders padding
            int calculatedWidth = Math.Max(titleWidth, listViewWidth);

            // Set dynamic ClientSize and MinimumSize instead of AutoSize
            ClientSize = new Size(calculatedWidth, 500);
            MinimumSize = new Size(calculatedWidth, 420);
            
            lblInfo.MaximumSize = new Size(calculatedWidth - Padding.Horizontal, 0);
        }

        private void ReloadProcessList()
        {
            listView.Items.Clear();
            var procs = MemoryOptimizer.GetHeavyProcesses(15, 100);
            foreach (var p in procs)
            {
                var item = new ListViewItem(p.Name);
                item.SubItems.Add(p.WorkingSetMB.ToString());
                item.SubItems.Add(p.Id.ToString());
                item.Tag = p;
                item.Checked = false;
                listView.Items.Add(item);
            }
        }

        public void RequestStop()
        {
            try { _cancellation?.Cancel(); } catch (ObjectDisposedException) { }
        }

        public async Task StopAndWaitAsync()
        {
            _closeRequested = true;
            RequestStop();
            var finished = _finished;
            if (finished != null) await finished.Task;
            if (!IsDisposed) Close();
        }

        private async void BtnTrim_Click(object sender, EventArgs e)
        {
            if (_finished != null || !_canStart()) return;
            var selected = listView.CheckedItems.Cast<ListViewItem>().Select(item => item.Tag as ProcessInfo).Where(item => item != null).Cast<ProcessInfo>().ToList();
            if (selected.Count == 0) return;
            int foregroundPid = MemoryHelper.GetForegroundProcessId();
            string foregroundName;
            long foregroundStart;
            try
            {
                using (var foreground = System.Diagnostics.Process.GetProcessById(foregroundPid))
                { foregroundName = foreground.ProcessName; foregroundStart = foreground.StartTime.ToUniversalTime().Ticks; }
            }
            catch { MessageBox.Show("Foreground identity unavailable; no operation performed.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            if (ForegroundPolicy.IsAmbiguousHost(foregroundName))
            { MessageBox.Show("Foreground host is ambiguous; no operation performed.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            var lease = OperationCoordinator.TryAcquire();
            if (lease == null) return;
            _onManualOperation();
            btnTrim.Enabled = false; btnRefresh.Enabled = false; listView.Enabled = false;
            var cancellation = new CancellationTokenSource();
            var finished = new TaskCompletionSource<bool>();
            _cancellation = cancellation; _finished = finished;
            if (!_canStart()) cancellation.Cancel();
            BatchOutcome? result = null;
            try
            {
                result = await Task.Run(() => AutomaticBatch.Run(selected, 15, cancellation.Token, item =>
                {
                    TargetOutcome CheckForeground()
                    {
                        bool snapshotOk = ProcessSnapshot.TryGetParents(out var parents);
                        return ForegroundPolicy.Assess(foregroundPid, foregroundName, item.Id, item.Name,
                            snapshotOk ? parents : null, ProcessSnapshot.MatchesForeground(foregroundPid, foregroundName, foregroundStart),
                            MemoryHelper.IsProtectedProcessName(item.Name));
                    }
                    TargetOutcome protection = CheckForeground();
                    if (protection != TargetOutcome.Succeeded) return protection;
                    return MemoryHelper.PurgeProcessWorkingSet(item, cancellation.Token, () => CheckForeground() == TargetOutcome.Succeeded);
                }));
            }
            catch (Exception ex) { AppLogger.Log("ERROR", "Targeted working set operation failed: " + ex.Message); }
            finally
            {
                lease.Dispose();
                cancellation.Dispose();
                _cancellation = null; _finished = null;
                finished.TrySetResult(true);
                if (!IsDisposed) { btnTrim.Enabled = true; btnRefresh.Enabled = true; listView.Enabled = true; }
            }
            if (_closeRequested || IsDisposed)
            {
                if (!IsDisposed) Close();
                return;
            }
            string message = result == null ? "Operation failed." :
                $"Working set API: succeeded={result.Succeeded}, failed={result.Failed}, skipped={result.Skipped}, not attempted={selected.Count - result.Succeeded - result.Failed - result.Skipped}; blocked={result.Blocked}; cancelled={result.Cancelled}. The effect may be temporary.";
            bool incomplete = result == null || result.Failed > 0 || result.Blocked || result.Cancelled;
            AppLogger.Log(incomplete ? "WARN" : "INFO", message);
            MessageBox.Show(message, Strings.ResourceManager.GetString("TrimTitle"), MessageBoxButtons.OK, incomplete ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            ReloadProcessList();
        }
    }
}
