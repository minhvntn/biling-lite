using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;

namespace Server.Admin.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private static bool _languageMetadataOverridden;

    static App()
    {
        ConfigureVietnameseCulture();
    }

    private static void ConfigureVietnameseCulture()
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("vi-VN").Clone();
        culture.DateTimeFormat.ShortDatePattern = "dd/MM/yyyy";
        culture.DateTimeFormat.DateSeparator = "/";
        culture.NumberFormat = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();

        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Thread.CurrentThread.CurrentCulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;

        if (!_languageMetadataOverridden)
        {
            _languageMetadataOverridden = true;
            try
            {
                FrameworkElement.LanguageProperty.OverrideMetadata(
                    typeof(FrameworkElement),
                    new FrameworkPropertyMetadata(XmlLanguage.GetLanguage("vi-VN")));
            }
            catch
            {
                // Metadata was already overridden in the current AppDomain.
            }
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        ConfigureVietnameseCulture();

        // Workaround for GPU driver/DWM artifacts where dialog content can appear duplicated.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        base.OnStartup(e);

        var loadingWindow = new StartupLoadingWindow();
        loadingWindow.Show();

        try
        {
            var mainWindow = new MainWindow
            {
                ShowInTaskbar = true,
            };

            mainWindow.StartupProgressChanged += (_, args) =>
            {
                loadingWindow.UpdateStatus(args.Message, args.ProgressPercent);
            };
            mainWindow.StartupInitializationCompleted += (_, success) =>
            {
                loadingWindow.Close();
                if (success)
                {
                    mainWindow.Activate();
                }
            };

            MainWindow = mainWindow;
            DispatcherUnhandledException += (_, exArgs) =>
            {
                mainWindow.RecordLocalAppServerError(
                    "Lỗi ngoại lệ chưa xử lý trên Server App",
                    exArgs.Exception?.Message ?? "Unknown UI error",
                    "Server.Admin.App");
            };
            mainWindow.Show();
        }
        catch (System.Exception ex)
        {
            loadingWindow.Close();
            MessageBox.Show(
                $"Không thể khởi động Server Admin: {ex.Message}",
                "Server Admin",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(-1);
        }
    }
}
