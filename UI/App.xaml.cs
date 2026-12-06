using System.Windows;

namespace RagBot.UI
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        private void App_Startup(object sender, StartupEventArgs e)
        {
            // แสดงหน้าต่างตั้งค่า Auto Key ขึ้นมาครั้งแรก
            var settings = new AutoKeySettings();
            settings.ShowDialog();
        }
    }
}