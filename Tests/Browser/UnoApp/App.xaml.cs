using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace UnoApp;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var window = new Window { Content = new TextBlock { Text = "Singulink.MonoWasm.CompactGcMemory test app" } };
        window.Activate();

        // The workload runs once the first frame is up.
        window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Workload.Run("uno"));
    }
}
