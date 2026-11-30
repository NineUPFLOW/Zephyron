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
/// Схема «Состояние» на «Обзоре» (docs/design/screens, drawFlow): компьютер слева, сеть справа
/// и три пути между ними — «десинк», «напрямую», «туннель».
/// </summary>
/// <remarks>
/// <para>
/// Ничего не придумывает: путь окрашен состоянием своего движка. Работает — линия акцентом
/// и по ней бегут светящиеся точки (по три на десинк и туннель за 3,6 с, две бледные на
/// «напрямую» за 5 с); выключен — серый пунктир без движения; сбой — красная линия с крестом.
/// Подписи («десинк», «напрямую», «туннель») без имён пресетов и серверов — это переходы
/// на свои страницы (<see cref="Go"/>).
/// </para>
/// <para>
/// Точки — <see cref="MatrixAnimationUsingPath"/> на RenderTransform, единственная бесконечная
/// анимация страницы. Стоит, когда <see cref="Motion.StillProperty"/> (окно скрыто или не
/// активно, анимации выключены, профиль «Лёгкий»), и пока схема не на экране.
/// </para>
/// </remarks>
public sealed class FlowLanes : Grid
{
    private const double Width0 = 760;

    private static readonly DoubleCollection Dashed = Frozen(3, 4);

    private sealed class Lane(string name, string go, int dots, double seconds, bool direct)
    {
        public readonly string Name = name;
        public readonly string Go = go;
        public readonly double Seconds = seconds;
        public readonly bool Direct = direct;
        public readonly double Y = direct ? 52 : go == "desync" ? 17 : 87;
        public readonly Path Rail = new() { StrokeThickness = 1.2, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
        public readonly Path Cross = new()
        {
            Data = Geometry.Parse("M -4,-4 L 4,4 M -4,4 L 4,-4"),
            StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        public readonly Grid[] Dots = Enumerable.Range(0, dots).Select(_ => Dot(direct)).ToArray();
        public readonly ContentControl Tag = new() { Cursor = Cursors.Hand };
        public readonly TextBlock Label = new() { FontSize = 12, Text = name, VerticalAlignment = VerticalAlignment.Center };
        public readonly Path Gear = new() { Width = 14, Height = 14, Stretch = Stretch.Uniform, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        public PathGeometry? Route;
        public HomeState State;
        public bool Moving;
    }

    private readonly Lane _desync = new("десинк", "desync", 3, 3.6, direct: false);
    private readonly Lane _direct = new("напрямую", "routes", 2, 5, direct: true);
    private readonly Lane _tunnel = new("туннель", "vpn", 3, 3.6, direct: false);
    private readonly Path _from = new() { Width = 20, Height = 20, Stretch = Stretch.Uniform, IsHitTestVisible = false };
    private readonly Path _to = new() { Width = 20, Height = 20, Stretch = Stretch.Uniform, IsHitTestVisible = false };
    private readonly Canvas _canvas = new() { ClipToBounds = false };

    private HomeState _state;

    /// <summary>Нажата подпись пути: <c>desync</c>, <c>routes</c> или <c>vpn</c> — Tag пункта меню.</summary>
    public event Action<string>? Go;

    public FlowLanes()
    {
        Height = 104;
        SnapsToDevicePixels = false;
        Children.Add(_canvas);

        _from.SetResourceReference(Path.DataProperty, "IcoDisplay");
        _to.SetResourceReference(Path.DataProperty, "IcoEarthLine");
        Canvas.SetLeft(_from, 20);
        Canvas.SetTop(_from, 42);

        foreach (var lane in Lanes())
        {
            lane.Cross.SetResourceReference(Shape.StrokeProperty, "Danger");
            lane.Gear.SetResourceReference(Path.DataProperty, "IcoSettings3Fill1");
            lane.Gear.SetResourceReference(Shape.FillProperty, "Muted");
            lane.Label.SetResourceReference(TextBlock.ForegroundProperty, "Text");

            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(lane.Label);

            if (!lane.Direct)
                content.Children.Add(lane.Gear);

            lane.Tag.Content = content;
            lane.Tag.ToolTip = lane.Direct ? "Маршруты: что идёт напрямую" : lane.Go == "desync" ? "Настройки десинка" : "Настройки VPN";
            System.Windows.Automation.AutomationProperties.SetName(lane.Tag, lane.Name);
            lane.Tag.MouseLeftButtonUp += (_, _) => Go?.Invoke(lane.Go);

            Canvas.SetTop(lane.Tag, lane.Y - 12);

            _canvas.Children.Add(lane.Rail);
            _canvas.Children.Add(lane.Cross);
            _canvas.Children.Add(lane.Tag);

            foreach (var dot in lane.Dots)
                _canvas.Children.Add(dot);
        }

        _canvas.Children.Add(_from);
        _canvas.Children.Add(_to);

        SizeChanged += (_, _) => Layout();
        IsVisibleChanged += (_, _) => Animate();
        Loaded += (_, _) => Animate();
        Unloaded += (_, _) => Stop();
    }

    /// <summary>Сколько путей сейчас в движении (для проверок).</summary>
    internal int RunningLanes => Lanes().Count(l => l.Moving);

    /// <summary><see cref="Motion"/> выставил «движение выключено» (окно скрыто или не активно, профиль «Лёгкий»).</summary>
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.Property == Motion.StillProperty)
            Animate();
    }

    /// <summary>Состояние путей: общее и каждого движка (<see cref="HomeState.Off"/> — движок не поднимали).</summary>
    public void Show(HomeState state, HomeState desync, HomeState tunnel)
    {
        _state = state;

        // «Напрямую» открыт, пока обход жив; у сбоя и выключенного — как у выключенного.
        _direct.State = state is HomeState.Running or HomeState.Degraded ? HomeState.Running
            : state == HomeState.Starting ? HomeState.Starting : HomeState.Off;
        _desync.State = desync;
        _tunnel.State = tunnel;

        foreach (var lane in Lanes())
            Paint(lane);

        Animate();
    }

    private IEnumerable<Lane> Lanes() => [_desync, _direct, _tunnel];

    private static DoubleCollection Frozen(params double[] values)
    {
        var collection = new DoubleCollection(values);
        collection.Freeze();
        return collection;
    }

    /// <summary>Светящаяся точка: ядро и мягкий ореол, оба цветом акцента (бледная — у «напрямую»).</summary>
    private static Grid Dot(bool dim)
    {
        var halo = new Ellipse { Width = 14, Height = 14, Opacity = 0.25 };
        var core = new Ellipse { Width = 5.2, Height = 5.2 };
        halo.SetResourceReference(Shape.FillProperty, "Accent");
        core.SetResourceReference(Shape.FillProperty, "Accent");

        var grid = new Grid
        {
            Width = 14,
            Height = 14,
            IsHitTestVisible = false,
            Visibility = Visibility.Hidden,
            Opacity = dim ? 0.5 : 1,
            RenderTransform = new MatrixTransform(),
        };
        grid.Children.Add(halo);
        grid.Children.Add(core);
        Canvas.SetLeft(grid, -7);
        Canvas.SetTop(grid, -7);

        return grid;
    }

    /// <summary>
    /// Раскладка по сетке прототипа (760×104): путь выходит из точки (44; 52), расходится
    /// плавной кривой, идёт ровно и сходится у правого узла.
    /// </summary>
    private void Layout()
    {
        double w = ActualWidth;

        if (w < 200)
            return;

        double right = w - 41;

        foreach (var lane in Lanes())
        {
            var figure = new PathFigure { StartPoint = new Point(44, 52), IsClosed = false };

            if (lane.Direct)
            {
                figure.Segments.Add(new LineSegment(new Point(right, 52), true));
            }
            else
            {
                double y = lane.Y;
                figure.Segments.Add(new BezierSegment(new Point(80, 52), new Point(80, y), new Point(130, y), true));
                figure.Segments.Add(new LineSegment(new Point(w - 86, y), true));
                figure.Segments.Add(new BezierSegment(new Point(w - 51, y), new Point(w - 51, 52), new Point(right, 52), true));
            }

            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            geometry.Freeze();
            lane.Route = geometry;
            lane.Rail.Data = geometry;

            Canvas.SetLeft(lane.Tag, Math.Max(150, w * 290 / Width0));
            Canvas.SetLeft(lane.Cross, w / 2);
            Canvas.SetTop(lane.Cross, lane.Y);

            // Новая геометрия — анимации заново по ней.
            Stop(lane);
        }

        Canvas.SetLeft(_to, w - 43);
        Canvas.SetTop(_to, 42);

        foreach (var lane in Lanes())
            Paint(lane);

        Animate();
    }

    /// <summary>Раскраска пути по состоянию: работает — акцент, выключен — серый пунктир, сбой — красный с крестом.</summary>
    private void Paint(Lane lane)
    {
        bool on = lane.State is HomeState.Starting or HomeState.Running or HomeState.Degraded;

        var (key, opacity, dash) = lane.State switch
        {
            HomeState.Starting or HomeState.Running => (lane.Direct ? "Text" : "Accent", lane.Direct ? 0.3 : 1.0, null),
            HomeState.Degraded => ("Warn", 1.0, Dashed),
            HomeState.Failed => ("Danger", 1.0, null),
            _ => ("Text", 0.18, Dashed),
        };

        lane.Rail.SetResourceReference(Shape.StrokeProperty, key);
        lane.Rail.Opacity = opacity;
        lane.Rail.StrokeDashArray = dash;
        lane.Cross.Visibility = lane.State == HomeState.Failed ? Visibility.Visible : Visibility.Collapsed;

        lane.Tag.SetResourceReference(StyleProperty, on && !lane.Direct ? "TagAcc" : "Tag");

        string icon = _state is HomeState.Off or HomeState.Failed ? "Faint" : "Accent";
        _from.SetResourceReference(Shape.FillProperty, icon);
        _to.SetResourceReference(Shape.FillProperty, icon);
    }

    /// <summary>Запускает бег точек по работающим путям или гасит его.</summary>
    private void Animate()
    {
        bool run = IsVisible && IsLoaded && Motion.Enabled && !Motion.GetStill(this);

        foreach (var lane in Lanes())
        {
            bool flows = run && lane.State is HomeState.Running or HomeState.Degraded && lane.Route is not null;

            if (flows && !lane.Moving)
            {
                int n = lane.Dots.Length;

                for (int k = 0; k < n; k++)
                {
                    var animation = new MatrixAnimationUsingPath
                    {
                        PathGeometry = lane.Route,
                        Duration = TimeSpan.FromSeconds(lane.Seconds),
                        BeginTime = TimeSpan.FromSeconds(-lane.Seconds / n * k),
                        RepeatBehavior = RepeatBehavior.Forever,
                        // У частично работающего пути точки идут медленнее.
                        SpeedRatio = lane.State == HomeState.Degraded ? 0.4 : 1,
                    };
                    Timeline.SetDesiredFrameRate(animation, 30);

                    lane.Dots[k].Visibility = Visibility.Visible;
                    ((MatrixTransform)lane.Dots[k].RenderTransform).BeginAnimation(MatrixTransform.MatrixProperty, animation);
                }

                lane.Moving = true;
            }
            else if (!flows && lane.Moving)
            {
                Stop(lane);
            }
        }
    }

    private void Stop()
    {
        foreach (var lane in Lanes())
            Stop(lane);
    }

    private static void Stop(Lane lane)
    {
        foreach (var dot in lane.Dots)
        {
            ((MatrixTransform)dot.RenderTransform).BeginAnimation(MatrixTransform.MatrixProperty, null);
            dot.Visibility = Visibility.Hidden;
        }

        lane.Moving = false;
    }
}
