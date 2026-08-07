using System;
using System.Drawing;
using System.Windows.Forms;
using WinMemoryOpt.Core;
using WinMemoryOpt.Resources;

namespace WinMemoryOpt.UI
{
    public class SettingsAppliedEventArgs : EventArgs
    {
        public int NewThreshold { get; }
        public string NewMode { get; }

        public SettingsAppliedEventArgs(int newThreshold, string newMode)
        {
            NewThreshold = newThreshold;
            NewMode = newMode;
        }
    }

    public class SettingsForm : Form
    {
        public event EventHandler<SettingsAppliedEventArgs>? SettingsApplied;

        public int SelectedThreshold { get; private set; }
        public string SelectedMode { get; private set; }

        private Label lblThreshold;
        private TextBox txtThreshold;
        private Label lblMode;
        private ComboBox cmbMode;
        private Label lblModeDesc;
        private Button btnApply;
        private Button btnCancel;
        private TableLayoutPanel mainLayout;
        private FlowLayoutPanel buttonLayout;

        public SettingsForm(int currentThreshold, string currentMode)
        {
            Font = SystemFonts.MessageBoxFont;
            AutoScaleDimensions = new SizeF(8F, 16F);
            AutoScaleMode = AutoScaleMode.Font;

            Text = Strings.ResourceManager.GetString("SettingsTitle");
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            Padding = new Padding(16);
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            SelectedThreshold = currentThreshold;
            SelectedMode = currentMode;

            mainLayout = new TableLayoutPanel();
            mainLayout.Dock = DockStyle.Fill;
            mainLayout.AutoSize = true;
            mainLayout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            mainLayout.ColumnCount = 1;

            lblThreshold = new Label();
            lblThreshold.Text = Strings.ResourceManager.GetString("SettingsThreshold");
            lblThreshold.AutoSize = true;
            lblThreshold.Margin = new Padding(0, 0, 0, 6);

            txtThreshold = new TextBox();
            txtThreshold.Text = currentThreshold.ToString();
            txtThreshold.Width = 140;
            txtThreshold.Margin = new Padding(0, 0, 0, 16);

            lblMode = new Label();
            lblMode.Text = Strings.ResourceManager.GetString("SettingsMode");
            lblMode.AutoSize = true;
            lblMode.Margin = new Padding(0, 0, 0, 6);

            cmbMode = new ComboBox();
            cmbMode.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbMode.Margin = new Padding(0, 0, 0, 16);
            cmbMode.Anchor = AnchorStyles.Left | AnchorStyles.Right;

            string[] modesList = new string[] { "Auto", "ProcessWorkingSet", "SystemStandbyList", "ModifiedPageList", "SystemWorkingSets" };
            foreach (string m in modesList)
            {
                cmbMode.Items.Add(m);
            }
            cmbMode.SelectedItem = currentMode;

            lblModeDesc = new Label();
            lblModeDesc.AutoSize = true;
            lblModeDesc.MaximumSize = new Size(380, 0);
            lblModeDesc.ForeColor = Color.FromArgb(70, 70, 70);
            lblModeDesc.Margin = new Padding(0, 0, 0, 20);

            cmbMode.SelectedIndexChanged += (s, e) => {
                string mode = cmbMode.SelectedItem?.ToString() ?? "Auto";
                lblModeDesc.Text = Strings.ResourceManager.GetString("Desc" + mode) ?? "";
            };

            lblModeDesc.Text = Strings.ResourceManager.GetString("Desc" + currentMode) ?? "";

            btnApply = new Button();
            btnApply.Text = Strings.ResourceManager.GetString("SettingsApply");
            btnApply.AutoSize = true;
            btnApply.MinimumSize = new Size(100, 32);
            btnApply.DialogResult = DialogResult.OK;
            btnApply.Margin = new Padding(10, 0, 0, 0);

            btnCancel = new Button();
            btnCancel.Text = Strings.ResourceManager.GetString("SettingsCancel");
            btnCancel.AutoSize = true;
            btnCancel.MinimumSize = new Size(100, 32);
            btnCancel.DialogResult = DialogResult.Cancel;
            btnCancel.Margin = new Padding(0);

            buttonLayout = new FlowLayoutPanel();
            buttonLayout.FlowDirection = FlowDirection.RightToLeft;
            buttonLayout.AutoSize = true;
            buttonLayout.Anchor = AnchorStyles.Right;
            buttonLayout.Controls.Add(btnCancel);
            buttonLayout.Controls.Add(btnApply);

            mainLayout.Controls.Add(lblThreshold);
            mainLayout.Controls.Add(txtThreshold);
            mainLayout.Controls.Add(lblMode);
            mainLayout.Controls.Add(cmbMode);
            mainLayout.Controls.Add(lblModeDesc);
            mainLayout.Controls.Add(buttonLayout);

            Controls.Add(mainLayout);

            AcceptButton = btnApply;
            CancelButton = btnCancel;

            btnApply.Click += BtnApply_Click;
        }

        private void BtnApply_Click(object sender, EventArgs e)
        {
            if (int.TryParse(txtThreshold.Text, out int newThreshold) && newThreshold > 0 && newThreshold <= 100)
            {
                string newMode = cmbMode.SelectedItem?.ToString() ?? "Auto";
                SelectedThreshold = newThreshold;
                SelectedMode = newMode;
                SettingsApplied?.Invoke(this, new SettingsAppliedEventArgs(newThreshold, newMode));
                DialogResult = DialogResult.OK;
                Close();
            }
            else
            {
                MessageBox.Show(Strings.ResourceManager.GetString("SettingsErrorText"),
                    Strings.ResourceManager.GetString("SettingsError"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                DialogResult = DialogResult.None;
            }
        }
    }
}
