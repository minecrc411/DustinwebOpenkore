using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Forms; // ต้องเพิ่ม Reference

namespace RagBot.UI
{
    public partial class AutoKeySettings : Window
    {
        // ค่าที่จะเก็บลง Config
        public System.Windows.Forms.Keys AutoPotionKey { get; set; } = System.Windows.Forms.Keys.F1;
        public System.Windows.Forms.Keys AutoSkillKey { get; set; } = System.Windows.Forms.Keys.F2;
        public bool AutoPotionEnabled { get; set; } = false;
        public bool AutoSkillEnabled { get; set; } = false;

        // Constructor รับค่าจาก Config
        public AutoKeySettings()
        {
            InitializeComponent();
            LoadSettings();
        }

        // โหลดค่าจาก Config ที่บันทึกไว้
        private void LoadSettings()
        {
            // โหลดค่าจากไฟล์ config (จะ Implement ต่อใน BotConfig)
            AutoPotionKey = System.Windows.Forms.Keys.F1; // ค่าเริ่มต้น
            AutoSkillKey = System.Windows.Forms.Keys.F2; // ค่าเริ่มต้น
            AutoPotionEnabled = false;
            AutoSkillEnabled = false;

            // แสดงค่าใน UI
            txtPotionKey.Text = AutoPotionKey.ToString();
            txtSkillKey.Text = AutoSkillKey.ToString();
            chkPotionAuto.IsChecked = AutoPotionEnabled;
            chkSkillAuto.IsChecked = AutoSkillEnabled;
        }

        // บันทึกค่าและปิดหน้าต่าง
        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            // บันทึกค่าลง Config
            AutoPotionEnabled = (bool)chkPotionAuto.IsChecked;
            AutoSkillEnabled = (bool)chkSkillAuto.IsChecked;

            // บันทึกลงไฟล์ (จะ Implement ใน BotConfig.Save())
            // BotConfig.SaveAutoKeySettings(AutoPotionKey, AutoSkillKey, AutoPotionEnabled, AutoSkillEnabled);

            // แสดงสถานะ
            System.Windows.MessageBox.Show($"บันทึกเรียบร้อยครับ:\n- Auto Potion: {AutoPotionKey} {(AutoPotionEnabled ? "[ON]" : "[OFF]")}\n- Auto Skill: {AutoSkillKey} {(AutoSkillEnabled ? "[ON]" : "[OFF]")}",
                           "บันทึกสำเร็จ", MessageBoxButton.OK, MessageBoxImage.Information);

            this.Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        // กดปุ่ม Set คีย์ Potion
        private void BtnSetPotionKey_Click(object sender, RoutedEventArgs e)
        {
            txtPotionKey.Text = "Press a key...";
            // ใช้ Forms แป๊ะจ๊ะ capture Key press
            var key = GetKeyFromUser();
            if (key != System.Windows.Forms.Keys.None)
            {
                AutoPotionKey = key;
                txtPotionKey.Text = key.ToString();
            }
        }

        // กดปุ่ม Set คีย์ Skill
        private void BtnSetSkillKey_Click(object sender, RoutedEventArgs e)
        {
            txtSkillKey.Text = "Press a key...";
            var key = GetKeyFromUser();
            if (key != System.Windows.Forms.Keys.None)
            {
                AutoSkillKey = key;
                txtSkillKey.Text = key.ToString();
            }
        }

        // Méthode รับ Key จากการกดบนคีย์บอร์ด
        private System.Windows.Forms.Keys GetKeyFromUser()
        {
            // แสดง Dialog รอให้ผู้ใช้กดคีย์
            // ในความจริงควรใช้ Global Hotkey Manager หรือ Hook คีย์
            using (var form = new System.Windows.Forms.Form())
            {
                form.Text = "Press a key";
                form.StartPosition = FormStartPosition.CenterScreen;
                form.FormBorderStyle = FormBorderStyle.FixedDialog;
                form.MaximizeBox = false;
                form.MinimizeBox = false;
                form.KeyPreview = true;
                form.KeyDown += (s, args) =>
                {
                    form.Close();
                    args.Handled = true;
                };
                form.ShowDialog();

                // คืนค่าจาก Key ที่กด (ตัวอย่างใช้ F1 เป็นค่าเริ่มต้น)
                // จริงๆ แล้วต้องแปลงจาก KeyEventArgs.KeyCode
                return AutoPotionKey; // Placeholder - จะต้องเก็บค่าจาก args
            }
        }

        // กา่เกิดขึ้นเมื่อ CheckBox Auto Potion เปลี่ยนสถานะ
        private void ChkPotionAuto_Checked(object sender, RoutedEventArgs e)
        {
            AutoPotionEnabled = true;
        }

        private void ChkPotionAuto_Unchecked(object sender, RoutedEventArgs e)
        {
            AutoPotionEnabled = false;
        }

        private void ChkSkillAuto_Checked(object sender, RoutedEventArgs e)
        {
            AutoSkillEnabled = true;
        }

        private void ChkSkillAuto_Unchecked(object sender, RoutedEventArgs e)
        {
            AutoSkillEnabled = false;
        }
    }
}