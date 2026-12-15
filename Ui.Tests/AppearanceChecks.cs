using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RimworldLauncher;
using RimworldLauncher.Core;

internal static partial class Program
{
    private static void RunAppearanceChecks(MainWindow window, LauncherService service, string qaRoot)
    {
        var picture = Path.Combine(qaRoot, "background-fixture.png");
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(new LinearGradientBrush(Color.FromRgb(24, 85, 110), Color.FromRgb(104, 44, 93), 25), null, new Rect(0, 0, 1280, 720));
            context.DrawEllipse(new SolidColorBrush(Color.FromRgb(110, 193, 188)), null, new Point(940, 260), 160, 160);
        }
        var bitmap = new RenderTargetBitmap(1280, 720, 96, 96, PixelFormats.Pbgra32); bitmap.Render(drawing);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using (var output = File.Create(picture)) png.Save(output);
        Call(window, "SetLauncherBackground", picture);
        var stored = service.LoadAppearance().LauncherImageId;
        Check(stored.Length == 64 && Get<Image>(window, "LauncherBackgroundImage").Source is not null, "selected launcher image is imported and previewed immediately");
        Get<Slider>(window, "LauncherShadeSlider").Value = 40;
        Call(window, "SaveLauncherShade_Click", null!, new RoutedEventArgs());
        Check(service.LoadAppearance().LauncherShade == 0.4, "launcher dimming setting persists");
        File.Delete(picture);
        Call(window, "InitializeAppearance");
        Check(Get<Image>(window, "LauncherBackgroundImage").Source is not null, "background survives original image being moved or deleted");
        Call(window, "ShowPage", "Home"); Render(window, Path.Combine(qaRoot, "custom-launcher-background.png"));
        Call(window, "ShowPage", "Settings"); Render(window, Path.Combine(qaRoot, "background-settings.png"));
        Render(window, Path.Combine(qaRoot, "background-settings-minimum.png"), 1160, 760);
        var badPicture = Path.Combine(qaRoot, "broken.jpg"); File.WriteAllText(badPicture, "not an image");
        bool rejected = false;
        try { Call(window, "SetLauncherBackground", badPicture); } catch (TargetInvocationException) { rejected = true; }
        Check(rejected && service.LoadAppearance().LauncherImageId == stored, "invalid picture leaves previous launcher background intact");
        if (!service.IsGameRunning())
        {
            var settings = JourneyField<LauncherSettings>(window, "settings");
            var defs = Path.Combine(settings.GamePath, "Data", "Core", "Defs", "Misc", "ExpansionDefs", "ExpansionDefs.xml");
            Write(defs, "<Defs><ExpansionDef><defName>Core</defName><backgroundPath>UI/HeroArt/BGPlanet</backgroundPath></ExpansionDef></Defs>");
            var config = Path.Combine(settings.DataPath, "Config", "ModsConfig.xml"); var before = File.ReadAllBytes(config);
            typeof(MainWindow).GetField("selectedGameImageId", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, stored);
            Wait((Task)Call(window, "ApplyGameBackgroundAsync")!);
            Check(((List<string>)Call(window, "CurrentOrder")!).Last() == LauncherService.BackgroundPackageId
                && before.SequenceEqual(File.ReadAllBytes(config)), "game background enters pending load order without silently writing game configuration");
            Call(window, "ResetGameBackground_Click", null!, new RoutedEventArgs());
            Check(!((List<string>)Call(window, "CurrentOrder")!).Contains(LauncherService.BackgroundPackageId)
                && before.SequenceEqual(File.ReadAllBytes(config)), "restore default removes only pending background mod and keeps game files intact");
        }
        else Console.WriteLine("SKIP game-background UI write checks while a real game is running.");
        Call(window, "ResetLauncherBackground_Click", null!, new RoutedEventArgs());
        Check(Get<Image>(window, "LauncherBackgroundImage").Source is null && service.LoadAppearance().LauncherImageId == "", "launcher background can return to default");
    }
}
