using System.Windows;
using System.Windows.Threading;
using fsm.Utils;

namespace fsm
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // FormatException’ları loglayalım ama popup göstermeyelim
            FormatDebug.Enable();

            this.DispatcherUnhandledException += App_DispatcherUnhandledException;
        }

        private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            // FormatException geldiyse yut, sadece log kalsın
            if (e.Exception is System.FormatException)
            {
                e.Handled = true;
                return;
            }
            // diğer hataları mevcut davranışında bırak
        }
    }
}
