using Avalonia.Controls;
using Avalonia.Threading;
using SamLoader.Gui.ViewModels;

namespace SamLoader.Gui.Views;

public partial class MainWindow : Window
{
    private LogViewModel? _log;

    public MainWindow()
    {
        InitializeComponent();
        if (!SystemMotion.AnimationsEnabled)
            PageHost.PageTransition = null;
        DataContextChanged += (_, _) =>
        {
            if (_log != null)
                _log.LinesAppended -= ScrollLogToEnd;
            _log = (DataContext as MainWindowViewModel)?.Log;
            if (_log != null)
                _log.LinesAppended += ScrollLogToEnd;
        };
    }

    private void ScrollLogToEnd()
    {
        var count = LogList.ItemCount;
        if (count > 0 && LogList.IsEffectivelyVisible)
            Dispatcher.UIThread.Post(() => LogList.ScrollIntoView(count - 1), DispatcherPriority.Background);
    }
}
