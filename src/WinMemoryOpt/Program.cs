using System;
using System.Threading;
using System.Windows.Forms;
using WinMemoryOpt.Core;

namespace WinMemoryOpt
{
    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length > 0 && (args[0].Equals("--en", StringComparison.OrdinalIgnoreCase) || args[0].Equals("-en", StringComparison.OrdinalIgnoreCase)))
            {
                var enCulture = new System.Globalization.CultureInfo("en-US");
                System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = enCulture;
                System.Globalization.CultureInfo.DefaultThreadCurrentCulture = enCulture;
                System.Globalization.CultureInfo.CurrentUICulture = enCulture;
                System.Globalization.CultureInfo.CurrentCulture = enCulture;
            }
            using (Mutex mutex = new Mutex(true, "Global\\WinMemoryOptimizerMutex", out bool createdNew))
            {
                if (!createdNew)
                {
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                AppConfig config = AppConfig.Load();
                
                AnalysisResult analysisResult = EventLogAnalyzer.Analyze(config.EventLogDays, config.Threshold);
                config.Threshold = analysisResult.RecommendedThreshold;
                config.Save();

                Application.Run(new UI.TrayApplicationContext(config));
            }
        }
    }
}