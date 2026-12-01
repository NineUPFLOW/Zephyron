using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Zephyron.Core;
using Zephyron.Core.Themes;

namespace Zephyron.Gui.Views;

/// <summary>
/// «Оформление»: тема, фон, текст, движение, меню в трее.
/// </summary>
/// <remarks>
/// <para>
/// Любая правка меняет <see cref="_set"/> и <see cref="_theme"/> и сразу применяется к окну
/// (<see cref="Commit"/>): тема собирается и записывается (<see cref="ThemeWriter"/>, если её
/// правили), настройки сохраняются, движение пересчитывается — как было до нового дизайна.
/// </para>
/// </remarks>
public partial class AppearanceView : UserControl
{
    /// <summary>Профили в порядке пунктов списка; «Авто» — null.</summary>
    private static readonly EffectsProfile?[] Profiles = [null, EffectsProfile.Full, EffectsProfile.Balanced, EffectsProfile.Lite];

    private const string ThemeFont = "как в теме";

    /// <summary>Шрифты меню: имя в списке → семейство в настройках; <c>null</c> — шрифт темы.</summary>
    private static readonly (string Label, string? Family)[] FontChoices =
        [(ThemeFont, null), ("Onest", "Onest"), ("Segoe UI", "Segoe UI"), ("Моноширинный", "Consolas")];

    // Настройки и тема, как они сейчас в окне; черновик — рядом.
    private AppSettings _applied = AppSettings.Fresh;
    private AppSettings _set = AppSettings.Fresh;
    private string _appliedId = Themes.DefaultId;
    private string _id = Themes.DefaultId;
    private Theme? _theme;
    private Theme? _pristine;

    /// <summary>Папка своей темы, в которую ляжет правка; <c>null</c> — новая папка (встроенные не перезаписываются).</summary>
    private string? _target;

    private IReadOnlyList<ThemeLoad> _loads = [];
    private bool _showing;

    public AppearanceView()
    {
        InitializeComponent();

        Slots.SetRight(ThemeCard, FindResource("ThemesLink"));

        Loaded += (_, _) => Start();
    }

    private bool Dirty => _set != _applied || _id != _appliedId || _theme != _pristine;

    private void Say(string text)
    {
        if (text.Length > 0)
            (Window.GetWindow(this) as MainWindow)?.Notify(text);
    }

    private void Start()
    {
        _applied = _set = AppSettings.Load(AppSettings.DefaultPath);
        _appliedId = Themes.Current;

        _loads = ThemeLoader.LoadAll();
        Pick(_appliedId);
    }

    /// <summary>Тема в черновик — как она лежит на диске.</summary>
    private void Pick(string id)
    {
        var load = _loads.FirstOrDefault(l => l.Id == id) ?? ThemeLoader.Load(id);

        _id = id;
        _pristine = _theme = load.Theme;
        _target = ThemeLoader.Shipped.Contains(id) ? null : id;

        Redraw();
    }

    /// <summary>Всё, что зависит от черновика: плитки, переключатели, предпросмотр, полоса «Применить».</summary>
    private void Redraw()
    {
        _showing = true;

        try
        {
            var tiles = _loads
                .Select(load => ThemeTile.From(load, load.Id == _id, key => (Brush)FindResource(key)))
                .ToList();

            ThemeList.ItemsSource = tiles;
            _chosenTile = tiles.FirstOrDefault(t => t.Chosen);

            if (_random is null)
                Preview.Show(_chosenTile?.Source, _chosenTile);

            DeleteThemeButton.Visibility = _target is not null && _theme == _pristine
                ? Visibility.Visible
                : Visibility.Collapsed;

            bool art = _theme?.Background is not null;

            ArtSwitch.IsChecked = art && _set.ThemeBackgroundShown;
            ArtSwitch.IsEnabled = art;
            BlurSwitch.IsChecked = _set.ThemeBlur;
            ArtClear.IsEnabled = _theme?.Background?.Image != _pristine?.Background?.Image;

            // Размытие, затемнение и укладка — только у картинки, и только пока она включена.
            bool shown = art && _set.ThemeBackgroundShown;

            foreach (UIElement part in new UIElement[] { BlurRow, DimRow, FitRow })
            {
                part.IsEnabled = shown;
                part.Opacity = shown ? 1 : 0.5;
            }

            ArtName.Text = _theme?.Background is not { } background
                ? "у этой темы нет картинки"
                : background.Image == _pristine?.Background?.Image
                    ? "картинка темы"
                    : (background.IsVideo ? "своё видео: " : "своя картинка: ") + Path.GetFileName(background.Image);

            RadioButton[] dims = [Dim0, Dim1, Dim2];
            dims[Math.Clamp(_set.ThemeDimSteps, 0, 2)].IsChecked = true;

            RadioButton[] fits = [Fit0, Fit1, Fit2];
            fits[(int)(_theme?.Background?.Fit ?? BackgroundFit.Cover)].IsChecked = true;

            FontDrop.Content = FontChoices.FirstOrDefault(f => f.Family == _set.UiFont).Label ?? _set.UiFont;
            ScaleDrop.Content = $"{Math.Round(_set.UiScale * 100):0} %";

            AnimationsSwitch.IsChecked = _set.Animations;

            RadioButton[] fx = [Fx0, Fx1, Fx2, Fx3];
            fx[Math.Max(0, Array.IndexOf(Profiles, _set.Effects))].IsChecked = true;

            WideSwitch.IsChecked = _set.HomeFullWidth;
            TrayBlurSwitch.IsChecked = _set.TrayBlur;
            TrayAlpha.Value = Math.Clamp(_set.TrayDensity, 40, 100);
            TrayAlphaText.Text = $"{TrayAlpha.Value:0} %";
        }
        finally
        {
            _showing = false;
        }

        // Как было до нового дизайна: выбор сразу виден в окне, без отдельного «Применить».
        if (Dirty)
            Commit();
    }

    /// <summary>Правка настроек в черновике.</summary>
    private void Draft(Func<AppSettings, AppSettings> change)
    {
        if (_showing)
            return;

        _set = change(_set);
        Redraw();
    }

    private void OnArt(object sender, RoutedEventArgs e) =>
        Draft(s => s with { ThemeBackgroundShown = ArtSwitch.IsChecked == true });

    private void OnBlur(object sender, RoutedEventArgs e) =>
        Draft(s => s with { ThemeBlur = BlurSwitch.IsChecked == true });

    private void OnDim(object sender, RoutedEventArgs e) =>
        Draft(s => s with { ThemeDimSteps = int.Parse((string)((FrameworkElement)sender).Tag) });

    private void OnAnimations(object sender, RoutedEventArgs e) =>
        Draft(s => s with { Animations = AnimationsSwitch.IsChecked == true });

    private void OnEffects(object sender, RoutedEventArgs e) =>
        Draft(s => s with { Effects = Profiles[int.Parse((string)((FrameworkElement)sender).Tag)] });

    private void OnWide(object sender, RoutedEventArgs e) =>
        Draft(s => s with { HomeFullWidth = WideSwitch.IsChecked == true });

    private void OnTrayBlur(object sender, RoutedEventArgs e) =>
        Draft(s => s with { TrayBlur = TrayBlurSwitch.IsChecked == true });

    private void OnTrayAlpha(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // Ползунок зажимает значение, пока разметка ещё читается и подписи рядом нет.
        if (TrayAlphaText is null)
            return;

        Draft(s => s with { TrayDensity = (int)Math.Round(e.NewValue) });
    }

    private void OnFit(object sender, RoutedEventArgs e)
    {
        if (_showing || _theme?.Background is not { } background)
            return;

        _theme = _theme with { Background = background with { Fit = (BackgroundFit)int.Parse((string)((FrameworkElement)sender).Tag) } };
        Redraw();
    }

    // ---------- шрифт и масштаб ----------

    private static void Menu(Button owner, IEnumerable<(string Label, Action Choose)> items)
    {
        var menu = new ContextMenu { PlacementTarget = owner, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };

        foreach (var (label, choose) in items)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => choose();
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    private void OnFontMenu(object sender, RoutedEventArgs e) =>
        Menu(FontDrop, FontChoices.Select<(string Label, string? Family), (string, Action)>(
            f => (f.Label, () => Draft(s => s with { UiFont = f.Family }))));

    private void OnScaleMenu(object sender, RoutedEventArgs e) =>
        Menu(ScaleDrop, Appearance.Scales.Select<double, (string, Action)>(
            scale => ($"{scale * 100:0} %", () => Draft(s => s with { UiScale = scale }))));

    // ---------- картинка фона ----------

    private void OnPickArt(object sender, RoutedEventArgs e)
    {
        if (_theme is null)
            return;

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            // Иначе диалог меняет рабочую папку, и config/, runtime/, engines/ ищутся не там.
            RestoreDirectory = true,
            Title = "Картинка или видео для фона",

            // Видео — живой фон по кругу (07.10); стекла под карточками у него нет.
            Filter = "Картинки и видео (PNG, JPG, MP4)|*.png;*.jpg;*.jpeg;*.mp4|Картинки (PNG, JPG)|*.png;*.jpg;*.jpeg|Видео (MP4)|*.mp4",
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;

        bool video = Path.GetExtension(dialog.FileName).Equals(".mp4", StringComparison.OrdinalIgnoreCase);
        long limit = video ? ThemeLoader.MaxVideoBytes : ThemeLoader.MaxImageBytes;

        if (new FileInfo(dialog.FileName).Length > limit)
        {
            Say($"{(video ? "Видео" : "Изображение")} больше {limit / 1024 / 1024} МБ — возьмите поменьше.");
            return;
        }

        var current = _theme.Background;

        _theme = _theme with
        {
            Background = new ThemeBackground
            {
                Image = dialog.FileName,
                Fit = current?.Fit ?? BackgroundFit.Cover,
                Dim = current?.Dim ?? 0.6,
                Blur = current?.Blur ?? 24,
            },
        };

        _set = _set with { ThemeBackgroundShown = true };
        Redraw();
    }

    private void OnClearArt(object sender, RoutedEventArgs e)
    {
        if (_theme is null)
            return;

        _theme = _theme with { Background = _pristine?.Background };
        Redraw();
    }

    // ---------- темы ----------

    private void OnTheme(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id })
            return;

        if (_loads.FirstOrDefault(l => l.Id == id) is { Ok: false } bad)
        {
            Say($"Тема «{bad.Theme?.Name ?? id}» не применяется: {string.Join("; ", bad.Problems.Take(2))}");
            return;
        }

        // Выбрали плитку — показанная случайная тема больше не нужна.
        ForgetRandom();
        Pick(id);
    }

    private ThemeTile? _chosenTile;

    /// <summary>Наведение на плитку: тема в предпросмотре, окно не трогается.</summary>
    private void OnTileHover(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ThemeTile tile })
            Preview.Show(tile.Source, tile);
    }

    private void OnTileLeave(object sender, RoutedEventArgs e) =>
        Preview.Show(_random?.Theme ?? _chosenTile?.Source, _random is null ? _chosenTile : null);

    /// <summary>Показанная, но не сохранённая случайная тема: черновик и он же, прочитанный как тема.</summary>
    private (ThemeDraft Draft, Theme Theme)? _random;

    /// <summary>
    /// «Случайная тема»: новая читаемая палитра (<see cref="RandomTheme"/>) — только в предпросмотре.
    /// </summary>
    /// <remarks>
    /// Владелец 02.12: «случайные темы не сохраняем просто по нажатию». Нажатие показывает тему,
    /// следующее — другую; на диск и в окно она попадает лишь по «Сохранить эту».
    /// Прочитать черновик темой можно только через файл — он пишется во временную папку и стирается.
    /// </remarks>
    private void OnRandomTheme(object sender, RoutedEventArgs e)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "zephyron-random-" + Guid.NewGuid().ToString("N"));

        try
        {
            var draft = RandomTheme.Create(Random.Shared);
            var id = ThemeWriter.Save(draft, root: scratch);

            if (ThemeLoader.Load(id, scratch) is not { Ok: true, Theme: { } theme })
            {
                Say("Случайная тема не прошла проверку — нажмите ещё раз.");
                return;
            }

            _random = (draft, theme);
            Preview.Show(theme, null);
            RandomSaveButton.Visibility = Visibility.Visible;
            Say($"В предпросмотре — «{theme.Name}». Нравится — «Сохранить эту»; нет — нажмите ещё раз.");
        }
        catch (Exception ex)
        {
            Say("Собрать тему не удалось: " + ex.GetBaseException().Message);
        }
        finally
        {
            try
            {
                Directory.Delete(scratch, recursive: true);
            }
            catch (Exception)
            {
                // Временная папка — не страшно, если осталась.
            }
        }
    }

    /// <summary>Сохраняет показанную случайную тему своей и применяет её.</summary>
    private void OnRandomSave(object sender, RoutedEventArgs e)
    {
        if (_random is not { } random)
            return;

        try
        {
            var id = ThemeWriter.Save(random.Draft);
            _loads = ThemeLoader.LoadAll();
            ForgetRandom();
            Pick(id);
            Say($"Тема «{random.Theme.Name}» сохранена и применена — её можно править или удалить.");
        }
        catch (Exception ex)
        {
            Say("Сохранить тему не удалось: " + ex.GetBaseException().Message);
        }
    }

    private void ForgetRandom()
    {
        _random = null;
        RandomSaveButton.Visibility = Visibility.Collapsed;
    }

    private void OnCreateTheme(object sender, RoutedEventArgs e) => OpenEditor(editing: false);

    private void OnEditTheme(object sender, RoutedEventArgs e) => OpenEditor(editing: true);

    /// <summary>
    /// Редактор правит черновик на глазах; «Отмена» возвращает прежний.
    /// «Править» у встроенной создаёт новую: встроенные не перезаписываются.
    /// </summary>
    private void OpenEditor(bool editing)
    {
        if (_theme is null)
        {
            Say("Нет темы, с которой можно начать: папки themes рядом с программой нет.");
            return;
        }

        var (before, target) = (_theme, _target);
        var window = new ThemeEditorWindow(_theme, editing ? _target : null) { Owner = Window.GetWindow(this) };

        window.Edited += edited =>
        {
            _theme = edited;
            _target = editing ? target : null;
        };

        if (window.ShowDialogDimmed() == true && window.Result is { } result)
        {
            _theme = result;
            _target = editing ? target : null;
        }
        else
        {
            (_theme, _target) = (before, target);
        }

        Redraw();
    }

    /// <summary>Удаляет выбранную свою тему в корзину; применённая сменяется «Сигналом».</summary>
    private void OnDeleteTheme(object sender, RoutedEventArgs e)
    {
        if (_target is not { } id || ThemeLoader.Shipped.Contains(id))
            return;

        var name = _theme?.Name ?? id;

        if (!ConfirmDialog.Ask(Window.GetWindow(this), $"Удалить тему «{name}»?",
                $"Папка themes\\{id} уйдёт в корзину Windows — оттуда её можно вернуть.", "Удалить", "Отмена",
                danger: true, defaultNo: true))
        {
            return;
        }

        try
        {
            // Сперва тёмная: тема с живым фоном держит ролик открытым, и папку Windows удалить не дала бы.
            if (id == Themes.Current)
            {
                Themes.Apply(Themes.DefaultId);

                var settings = AppSettings.Load(AppSettings.DefaultPath);

                if (string.Equals(settings.Theme, id, StringComparison.OrdinalIgnoreCase))
                    (settings with { Theme = null }).Save(AppSettings.DefaultPath);
            }

            ThemeWriter.Delete(id);
            Say($"Тема «{name}» удалена — папка в корзине");
        }
        catch (Exception ex)
        {
            Say("Удалить не удалось: " + ex.GetBaseException().Message);
        }

        _loads = ThemeLoader.LoadAll();
        _applied = AppSettings.Load(AppSettings.DefaultPath);
        _appliedId = Themes.Current;
        _set = _applied;
        Pick(_appliedId);
    }

    private void OnExportTheme(object sender, RoutedEventArgs e)
    {
        if (_theme != _pristine || !_loads.Any(l => l.Id == _id))
        {
            Say("Сначала примените тему — в файл уходит записанная");
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            // Иначе диалог меняет рабочую папку, и config/, runtime/, engines/ ищутся не там.
            RestoreDirectory = true,
            Title = "Сохранить тему",
            FileName = $"zephyron-{_id}.zip",
            Filter = "Тема Zephyron (*.zip)|*.zip",
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;

        try
        {
            ThemeWriter.Export(_id, dialog.FileName);
            Say($"Тема сохранена: {Path.GetFileName(dialog.FileName)}");
        }
        catch (Exception ex)
        {
            Say("Сохранить не удалось: " + ex.GetBaseException().Message);
        }
    }

    private void OnImportTheme(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            // Иначе диалог меняет рабочую папку, и config/, runtime/, engines/ ищутся не там.
            RestoreDirectory = true,
            Title = "Взять тему",
            Filter = "Тема Zephyron (*.zip)|*.zip",
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;

        try
        {
            var id = ThemeWriter.Import(dialog.FileName);
            var load = ThemeLoader.Load(id);

            _loads = ThemeLoader.LoadAll();

            if (load.Ok)
            {
                Pick(id);
                Say($"Загружена и применена «{load.Theme!.Name}»");
            }
            else
            {
                Redraw();
                Say($"Загружена в themes\\{id}, но не применится: {string.Join("; ", load.Problems.Take(2))}");
            }
        }
        catch (Exception ex)
        {
            Say("Загрузить не удалось: " + ex.GetBaseException().Message);
        }
    }

    /// <summary>
    /// «Каталог тем»: свои темы — папки в themes рядом с программой, каталога в сети у программы нет.
    /// </summary>
    private void OnThemesFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(ThemeLoader.DefaultRoot);
            Process.Start(new ProcessStartInfo { FileName = ThemeLoader.DefaultRoot, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Say("Папку тем открыть не удалось: " + ex.GetBaseException().Message);
        }
    }

    // ---------- применить ----------

    /// <summary>Записывает выбор и применяет его к окну тем же путём, что прежние переключатели.</summary>
    private void Commit()
    {
        if (_theme is null)
            return;

        try
        {
            var id = _id;

            // Править правили — записываем (встроенная уходит новой темой).
            if (_theme != _pristine)
            {
                var name = _target is null && _theme.Name == _pristine?.Name ? _theme.Name + " — моя" : _theme.Name;

                id = ThemeWriter.Save(new ThemeDraft
                {
                    Name = name,
                    Author = _theme.Author,
                    Colors = _theme.Colors,
                    Font = _theme.Fonts.Ui == "Onest, Segoe UI" ? null : _theme.Fonts.Ui,
                    BackgroundSource = _theme.Background?.Image,
                    Fit = _theme.Background?.Fit ?? BackgroundFit.Cover,
                    Dim = _theme.Background?.Dim ?? 0.5,
                    Blur = _theme.Background?.Blur ?? 24,
                    HomeX = _theme.Background?.HomeX,
                    HomeY = _theme.Background?.HomeY,
                    HomeSize = _theme.Background?.HomeSize,
                    HomeSide = _theme.Background?.HomeSide ?? HomeSide.Left,
                    HomeFullWidth = _theme.HomeFullWidth,
                }, _target);
            }

            var settings = _set with { Theme = id };
            var result = Themes.Apply(id, settings);

            if (!result.Ok)
            {
                Say($"Тема не применилась: {string.Join("; ", result.Problems.Take(2))}");
                return;
            }

            // Пишем только применившееся: иначе при следующем запуске тема не встанет.
            settings.Save(AppSettings.DefaultPath);
            Motion.Refresh();

            // Живой фон темы — тоже движение: с выключенными анимациями стоит.
            BackdropVideo.Update();

            _loads = ThemeLoader.LoadAll();
            _applied = _set = settings;
            _appliedId = Themes.Current;
            Pick(_appliedId);

        }
        catch (Exception ex)
        {
            Say("Применить не удалось: " + ex.GetBaseException().Message);
        }
    }
}
