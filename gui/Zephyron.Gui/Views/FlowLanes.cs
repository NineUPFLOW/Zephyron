using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Zephyron.Gui.Views;

/// <summary>
/// Состояние обхода и его движков на «Обзоре»: одно значение на схему и подписи.
/// </summary>
public enum HomeState { Off, Starting, Running, Degraded, Failed }

/// <summary>
/// «Состояние» на «Обзоре»: знак обхода с крупной подписью слева и три пути справа —
/// «десинк», «напрямую», «туннель», у каждого свой огонёк.
/// </summary>
/// <remarks>
/// <para>
/// Владелец 01.12: прежняя схема с бегущими по кривым точками «не нравится» — по ней не
/// читалось, что происходит. Теперь состояние сказано словами («Обход работает»,
/// «Запускается…», «Работает частично», «Сбой», «Обход выключен»), а движение его
/// подтверждает: работает — знак мягко дышит кольцом, огоньки работающих путей пульсируют;
/// запускается — вокруг знака бежит дуга; сбой — красный знак с восклицанием, без движения;
/// выключен — серый, без движения.
/// </para>
/// <para>
/// Ничего не придумывает: огонёк пути окрашен состоянием своего движка. Подписи путей —
/// переходы на свои страницы (<see cref="Go"/>).
/// </para>
/// <para>
/// Все циклы стоят, когда <see cref="Motion.StillProperty"/> (окно скрыто или не активно,
/// анимации выключены, профиль «Лёгкий»), и пока блок не на экране.
/// </para>
/// </remarks>
public sealed class FlowLanes : Grid
{
    private const double Orb = 46;

    private sealed class Lane(string name, string go, string hint)
    {
        public readonly string Name = name;
        public readonly string Go = go;
        public readonly Ellipse Core = new() { Width = 8, Height = 8 };
        public readonly Ellipse Halo = new()
        {
            Width = 8,
            Height = 8,
            Opacity = 0,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1),
        };
        public readonly TextBlock Label = new() { FontSize = 13, Text = name, Width = 74, VerticalAlignment = VerticalAlignment.Center };
        public readonly TextBlock Word = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        public readonly Border Row = new() { Cursor = Cursors.Hand, Background = Brushes.Transparent, Padding = new Thickness(8, 3, 8, 3), CornerRadius = new CornerRadius(6), ToolTip = hint };
        public HomeState State;
        public bool Moving;
    }

    private readonly Lane _desync = new("Десинк", "desync", "Настройки десинка");
    private readonly Lane _direct = new("Напрямую", "routes", "Маршруты: что идёт напрямую");
    private readonly Lane _tunnel = new("Туннель", "vpn", "Настройки VPN");

    private readonly Ellipse _orb = new() { Width = Orb, Height = Orb };
    private readonly Ellipse _ring = new()
    {
        Width = Orb,
        Height = Orb,
        StrokeThickness = 2,
        Opacity = 0,
        RenderTransformOrigin = new Point(0.5, 0.5),
        RenderTransform = new ScaleTransform(1, 1),
    };
    private readonly Path _arc = new()
    {
        Width = Orb + 10,
        Height = Orb + 10,
        StrokeThickness = 2.5,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        Visibility = Visibility.Hidden,
        RenderTransformOrigin = new Point(0.5, 0.5),
        RenderTransform = new RotateTransform(0),
        // Четверть окружности радиусом 28 вокруг центра (28; 28).
        Data = Geometry.Parse("M 28,2 A 26,26 0 0 1 54,28"),
    };
    private readonly Path _glyph = new() { Width = 20, Height = 20, Stretch = Stretch.Uniform };
    private readonly TextBlock _headline = new() { FontSize = 18, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _subline = new() { FontSize = 12.5, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap };

    private HomeState _state;
    private bool _orbMoving;

    /// <summary>Запуск — это перезапуск: подпись «Перезапускается…».</summary>
    public bool Restarting { get; set; }

    /// <summary>Нажата подпись пути: <c>desync</c>, <c>routes</c> или <c>vpn</c> — Tag пункта меню.</summary>
    public event Action<string>? Go;

    public FlowLanes()
    {
        Height = 104;
        Margin = new Thickness(20, 0, 20, 0);

        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Orb + 22) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Знак обхода: кольцо-пульс, дуга запуска, круг и значок.
        var sign = new Grid { Width = Orb + 10, Height = Orb + 10, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        sign.Children.Add(Centered(_ring));
        sign.Children.Add(Centered(_orb));
        sign.Children.Add(_arc);
        sign.Children.Add(Centered(_glyph));
        Children.Add(sign);

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        words.Children.Add(_headline);
        words.Children.Add(_subline);
        SetColumn(words, 1);
        Children.Add(words);

        _headline.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        _subline.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        var lanes = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        SetColumn(lanes, 2);
        Children.Add(lanes);

        foreach (var lane in Lanes())
        {
            lane.Label.SetResourceReference(TextBlock.ForegroundProperty, "Text");

            var light = new Grid { Width = 22, Height = 22, Margin = new Thickness(0, 0, 4, 0), IsHitTestVisible = false };
            light.Children.Add(Centered(lane.Halo));
            light.Children.Add(Centered(lane.Core));

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(light);
            row.Children.Add(lane.Label);
            row.Children.Add(lane.Word);

            lane.Row.Child = row;
            System.Windows.Automation.AutomationProperties.SetName(lane.Row, lane.Name);
            lane.Row.MouseLeftButtonUp += (_, _) => Go?.Invoke(lane.Go);
            lane.Row.MouseEnter += (_, _) => lane.Row.SetResourceReference(Border.BackgroundProperty, "WashHover");
            lane.Row.MouseLeave += (_, _) => lane.Row.Background = Brushes.Transparent;
            lanes.Children.Add(lane.Row);
        }

        IsVisibleChanged += (_, _) => Animate();
        Loaded += (_, _) => Animate();
        Unloaded += (_, _) => Stop();

        Show(HomeState.Off, HomeState.Off, HomeState.Off);
    }

    /// <summary>Сколько путей сейчас пульсирует (для проверок).</summary>
    internal int RunningLanes => Lanes().Count(l => l.Moving);

    /// <summary>Крупная подпись состояния — для проверок и диктора.</summary>
    internal string Headline => _headline.Text;

    /// <summary><see cref="Motion"/> выставил «движение выключено» (окно скрыто или не активно, профиль «Лёгкий»).</summary>
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.Property == Motion.StillProperty)
            Animate();
    }

    /// <summary>Состояние: общее и каждого движка (<see cref="HomeState.Off"/> — движок не поднимали).</summary>
    public void Show(HomeState state, HomeState desync, HomeState tunnel)
    {
        _state = state;

        // «Напрямую» открыт, пока обход жив; у сбоя и выключенного — как у выключенного.
        // «Напрямую» идёт, пока обход включён, — и при сбое одного движка: напрямую трафик никто не ведёт,
        // и «выключен» рядом с работающим туннелем было неправдой (отчёт 06.12).
        _direct.State = state is HomeState.Running or HomeState.Degraded or HomeState.Failed ? HomeState.Running
            : state == HomeState.Starting ? HomeState.Starting : HomeState.Off;
        _desync.State = desync;
        _tunnel.State = tunnel;

        Paint();
        Animate();
    }

    private IEnumerable<Lane> Lanes() => [_desync, _direct, _tunnel];

    private static FrameworkElement Centered(FrameworkElement element)
    {
        element.HorizontalAlignment = HorizontalAlignment.Center;
        element.VerticalAlignment = VerticalAlignment.Center;
        return element;
    }

    private static string Key(HomeState state) => state switch
    {
        HomeState.Starting or HomeState.Running => "Accent",
        HomeState.Degraded => "Warn",
        HomeState.Failed => "Danger",
        _ => "Faint",
    };

    private void Paint()
    {
        var key = Key(_state);

        _orb.SetResourceReference(Shape.FillProperty, key);
        _orb.Opacity = _state == HomeState.Off ? 0.35 : 0.22;
        _ring.SetResourceReference(Shape.StrokeProperty, key);
        _arc.SetResourceReference(Shape.StrokeProperty, key);
        _glyph.SetResourceReference(Shape.FillProperty, key);
        _glyph.SetResourceReference(Path.DataProperty, _state switch
        {
            HomeState.Failed => "IcoErrorWarningLine",
            HomeState.Degraded => "IcoErrorWarningLine",
            HomeState.Off => "IcoOutlinePowerSettingsNew",
            _ => "IcoShieldKeyholeLine",
        });

        var carrying = Lanes().Where(l => l.State is HomeState.Running or HomeState.Degraded).Select(l => l.Name.ToLowerInvariant()).ToList();

        (_headline.Text, _subline.Text) = _state switch
        {
            HomeState.Starting when Restarting => ("Перезапускается…", "Движки останавливаются и поднимаются заново — обычно до полуминуты."),
            HomeState.Starting => ("Запускается…", "Движки поднимаются — обычно до полуминуты."),
            HomeState.Running => ("Обход работает", "Трафик идёт: " + string.Join(", ", carrying) + "."),
            HomeState.Degraded => ("Работает частично", "Часть движков не в порядке — подробности в «Диагностике»."),
            HomeState.Failed when _desync.State is HomeState.Running or HomeState.Degraded || _tunnel.State is HomeState.Running or HomeState.Degraded
                => ("Сбой", "Часть обхода не работает — что упало, сказано выше. Работает: " + string.Join(", ", carrying) + "."),
            HomeState.Failed => ("Сбой", "Обход не работает — что упало, сказано выше."),
            _ => ("Обход выключен", "Сайты идут как без программы. Включить — кнопкой слева вверху."),
        };

        System.Windows.Automation.AutomationProperties.SetName(this, _headline.Text);

        foreach (var lane in Lanes())
        {
            var laneKey = Key(lane.State);
            lane.Core.SetResourceReference(Shape.FillProperty, laneKey);
            lane.Halo.SetResourceReference(Shape.FillProperty, laneKey);
            lane.Word.SetResourceReference(TextBlock.ForegroundProperty, lane.State == HomeState.Off ? "Faint" : laneKey);
            lane.Word.Text = lane.State switch
            {
                HomeState.Starting => "запуск",
                HomeState.Running => "работает",
                HomeState.Degraded => "с перебоями",
                HomeState.Failed => "сбой",
                _ => "выключен",
            };
        }
    }

    /// <summary>Запускает пульс работающих путей и знак обхода или гасит их.</summary>
    private void Animate()
    {
        bool run = IsVisible && IsLoaded && Motion.Enabled && !Motion.GetStill(this);

        foreach (var lane in Lanes())
        {
            bool pulse = run && lane.State is HomeState.Running or HomeState.Degraded;

            if (pulse && !lane.Moving)
            {
                // У частично работающего пути пульс реже.
                Breathe(lane.Halo, lane.State == HomeState.Degraded ? 3.2 : 1.8, 2.6, 0.55);
                lane.Moving = true;
            }
            else if (!pulse && lane.Moving)
            {
                Still(lane.Halo);
                lane.Moving = false;
            }
        }

        bool spin = run && _state == HomeState.Starting;
        bool breathe = run && _state is HomeState.Running or HomeState.Degraded;

        Still(_ring);
        _arc.RenderTransform.BeginAnimation(RotateTransform.AngleProperty, null);
        _arc.Visibility = Visibility.Hidden;
        _orbMoving = false;

        if (spin)
        {
            var turn = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(turn, 30);
            _arc.Visibility = Visibility.Visible;
            _arc.RenderTransform.BeginAnimation(RotateTransform.AngleProperty, turn);
            _orbMoving = true;
        }
        else if (breathe)
        {
            Breathe(_ring, _state == HomeState.Degraded ? 3.6 : 2.6, 1.45, 0.6);
            _orbMoving = true;
        }
        else if (!run && _state == HomeState.Starting)
        {
            // Без движения запуск всё равно виден: дуга стоит.
            _arc.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Расходящееся кольцо: растёт и тает, заново по кругу.</summary>
    private static void Breathe(Shape shape, double seconds, double scale, double opacity)
    {
        var period = TimeSpan.FromSeconds(seconds);
        var grow = new DoubleAnimation(1, scale, period) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        var fade = new DoubleAnimation(opacity, 0, period) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(grow, 30);
        Timeline.SetDesiredFrameRate(fade, 30);

        var transform = (ScaleTransform)shape.RenderTransform;
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        shape.BeginAnimation(OpacityProperty, fade);
    }

    private static void Still(Shape shape)
    {
        var transform = (ScaleTransform)shape.RenderTransform;
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        shape.BeginAnimation(OpacityProperty, null);
        shape.Opacity = 0;
    }

    /// <summary>Идёт ли движение у знака обхода (для проверок).</summary>
    internal bool OrbMoving => _orbMoving;

    private void Stop()
    {
        foreach (var lane in Lanes())
        {
            Still(lane.Halo);
            lane.Moving = false;
        }

        Still(_ring);
        _arc.RenderTransform.BeginAnimation(RotateTransform.AngleProperty, null);
        _orbMoving = false;
    }
}
