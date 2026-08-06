using System;
using System.Collections.Generic;
using System.Drawing;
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

        public ProcessTrimmerForm()
        {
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
                item.Checked = true;
                listView.Items.Add(item);
            }
        }

        private void BtnTrim_Click(object sender, EventArgs e)
        {
            int trimmedCount = 0;
            List<string> trimmedNames = new List<string>();

            foreach (ListViewItem item in listView.Items)
            {
                if (item.Checked)
                {
                    if (int.TryParse(item.SubItems[2].Text, out int targetPid))
                    {
                        string pName = item.SubItems[0].Text;
                        if (MemoryHelper.PurgeProcessWorkingSetById(targetPid))
                        {
                            trimmedCount++;
                            trimmedNames.Add(pName);
                        }
                    }
                }
            }

            if (trimmedCount > 0)
            {
                string namesStr = string.Join(", ", trimmedNames);
                AppLogger.Log("SUCCESS", $"Targeted App Trimmer manually compressed {trimmedCount} app(s): {namesStr}");
            }

            string successMsg = string.Format(Strings.ResourceManager.GetString("TrimSuccess") ?? "", trimmedCount);
            MessageBox.Show(successMsg, Strings.ResourceManager.GetString("TrimTitle"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            
            ReloadProcessList();
        }
    }
}
