using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Vortice.DXGI;
using YukkuriMovieMaker.Plugin;

namespace Ymm4WithAI;

internal static class NvencInstaller
{
    private const uint NvidiaVendorId = 0x10DE;

    public static string BundledYmmePath => Path.Combine(
        AppContext.BaseDirectory, "user", "plugin", "Ymm4WithAI", "optional", "NVEncPlugin.ymme");

    public static bool IsInstalled()
    {
        try
        {
            return PluginLoader.VideoFileWriterPlugins.Any(p =>
                p is not null && (
                    (p.GetType().FullName ?? "").Contains("NVEnc", StringComparison.OrdinalIgnoreCase) ||
                    (p.Name ?? "").Contains("NVENC", StringComparison.OrdinalIgnoreCase)));
        }
        catch
        {
            return false;
        }
    }

    public static bool HasNvidiaGpu()
    {
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (int i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
            {
                using (adapter)
                {
                    if (adapter.Description1.VendorId == NvidiaVendorId)
                        return true;
                }
            }
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("DXGI GPU detection failed: {0}", ex.Message);
        }
        return false;
    }

    public static bool ShouldOfferInstall() =>
        !BridgePermissions.Current.SuppressNvencPrompt
        && !IsInstalled()
        && File.Exists(BundledYmmePath)
        && HasNvidiaGpu();

    public static void LaunchInstaller()
    {
        string ymmePath = BundledYmmePath;
        if (!File.Exists(ymmePath))
            throw new FileNotFoundException("同梱の NVEncPlugin.ymme が見つかりません。", ymmePath);

        string? installerPath = ResolveInstallerPath();
        if (installerPath is not null)
        {
            var psi = new ProcessStartInfo(installerPath)
            {
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory
            };
            psi.ArgumentList.Add(ymmePath);
            Process.Start(psi);
            return;
        }

        // Fallback: open via Windows .ymme association if the bundled installer path changes in a future YMM4 version.
        Process.Start(new ProcessStartInfo(ymmePath) { UseShellExecute = true });
    }

    private static string? ResolveInstallerPath()
    {
        var appDirs = typeof(YukkuriMovieMaker.App).Assembly.GetType("YukkuriMovieMaker.Commons.AppDirectories");
        if (appDirs?.GetProperty("ResourceDirectory", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is string resourceDir)
        {
            string candidate = Path.Combine(resourceDir, "bin", "Installer", "YukkuriMovieMaker.Plugin.Installer.exe");
            if (File.Exists(candidate))
                return candidate;
        }

        string fallback = Path.Combine(AppContext.BaseDirectory, "Resources", "bin", "Installer", "YukkuriMovieMaker.Plugin.Installer.exe");
        return File.Exists(fallback) ? fallback : null;
    }

    public static void MaybePromptInstall(Window? owner)
    {
        if (!ShouldOfferInstall())
            return;

        var dialog = new Window
        {
            Title = "NVENC プラグイン出力の推奨",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Owner = owner
        };

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock
        {
            Text = "NVIDIA GPU が検出されました。",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        });
        root.Children.Add(new TextBlock
        {
            Text = "同梱の「NVENC プラグイン出力（MIT ライセンス）」を導入すると、動画区間の書き出しが高速になるため推奨されます。\n\n"
                + "有効化（インストール）しますか？\n"
                + "「はい」を押すと、現在開いている YMM4 のプラグインインストーラーが起動し、ライセンスの確認と同意画面が表示されます。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14)
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var suppressBtn = new Button
        {
            Content = "2度と表示しない",
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 8, 0)
        };
        var noBtn = new Button
        {
            Content = "いいえ",
            Padding = new Thickness(14, 4, 14, 4),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true
        };
        var yesBtn = new Button
        {
            Content = "はい",
            Padding = new Thickness(16, 4, 16, 4),
            IsDefault = true
        };

        suppressBtn.Click += (_, _) =>
        {
            try { (BridgePermissions.Current with { SuppressNvencPrompt = true }).Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            dialog.Close();
        };
        noBtn.Click += (_, _) => dialog.Close();
        yesBtn.Click += (_, _) =>
        {
            dialog.Close();
            try
            {
                LaunchInstaller();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    owner,
                    $"プラグインインストーラーを起動できませんでした。\n{ex.Message}",
                    "YMM4 with AI",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        };

        buttons.Children.Add(suppressBtn);
        buttons.Children.Add(noBtn);
        buttons.Children.Add(yesBtn);
        root.Children.Add(buttons);
        dialog.Content = root;
        dialog.ShowDialog();
    }
}
