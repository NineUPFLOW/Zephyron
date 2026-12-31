using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace Zephyron.Gui.Views;

/// <summary>
/// Окно закачки обновления: полоса, «57 из 126 МБ · 12 МБ/с», сколько осталось и четыре шага.
/// Само ничего не качает — его кормит <see cref="UpdatePanel"/> долей готового.
/// </summary>
public partial class UpdateProgressWindow : Window
{
    private static readonly object AllGate = new();
    private static readonly List<WeakReference<UpdateProgressWindow>> All = [];
    private readonly long _size;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly CancellationTokenSource _cancel = new();

    /// <summary>Отмена закачки; сработает по «Отменить» и по закрытию окна.</summary>
    public CancellationToken Token => _cancel.Token;

    /// <param name="version">Версия, которую качаем.</param>
    /// <param name="size">Размер архива в байтах; 0 — неизвестен, тогда без мегабайт и скорости.</param>
    public UpdateProgressWindow(string version, long size)
    {
        InitializeComponent();

        _size = size;
        Head.Text = $"Скачиваю версию {version.TrimStart('v', 'V')}";
        Report(0);
        SetStep(0);
        lock (AllGate)
            All.Add(new WeakReference<UpdateProgressWindow>(this));

        Closing += (_, _) =>
        {
            _cancel.Cancel();
            lock (AllGate)
                All.RemoveAll(r => !r.TryGetTarget(out var window) || ReferenceEquals(window, this));
        };
    }

    /// <summary>Прерывает закачки, когда главное окно закрывается из трея.</summary>
    internal static void CancelAll()
    {
        WeakReference<UpdateProgressWindow>[] windows;
        lock (AllGate)
            windows = All.ToArray();

        foreach (var weak in windows)
            if (weak.TryGetTarget(out var window))
            {
                try { window.Close(); } catch (Exception) { }
            }
    }

    /// <summary>Доля скачанного, 0…1.</summary>
    public void Report(double fraction)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        Bar.Value = fraction;

        if (_size <= 0)
        {
            Note.Text = $"{fraction * 100:0} %";
            Remaining.Text = string.Empty;
            return;
        }

        double seconds = _clock.Elapsed.TotalSeconds;
        double done = fraction * _size / 1048576d;
        double speed = seconds > 0.5 ? done / seconds : 0;

        Note.Text = $"{done:0} из {_size / 1048576d:0} МБ" + (speed > 0 ? $" · {speed:0.#} МБ/с" : string.Empty);
        Remaining.Text = speed > 0 && fraction < 1 ? $"осталось {Math.Ceiling((_size / 1048576d - done) / speed):0} с" : string.Empty;
    }

    /// <summary>Отмечает текущий шаг: пройденные и текущий — белым, остальные — бледно.</summary>
    public void SetStep(int step)
    {
        for (int i = 0; i < Steps.Children.Count; i++)
        {
            var line = (TextBlock)Steps.Children[i];
            line.Text = (i < step ? "✓ " : i == step ? "● " : "○ ") + line.Text.TrimStart('✓', '●', '○', ' ');
            line.SetResourceReference(TextBlock.ForegroundProperty, i <= step ? "Text" : "Faint");
        }

        CancelButton.IsEnabled = step < 2;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
