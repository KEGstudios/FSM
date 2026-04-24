using System.Windows;

namespace fsm
{
    public partial class StartWindow : Window
    {
        public StartWindow()
        {
            InitializeComponent();
        }

        private void OpenFileScan_Click(object sender, RoutedEventArgs e)
        {
            var win = new MainWindow();
            win.Show();
            this.Close();
        }

        private void OpenAdExport_Click(object sender, RoutedEventArgs e)
        {
            var win = new AdExportWindow();
            win.Show();
            this.Close();
        }
    }
}
