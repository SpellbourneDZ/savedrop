using Microsoft.Win32;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;

namespace SaveDrop;

public partial class MainWindow : Window
{
    // Keep keyboard focus for editing and Tab order even when the pointer hides its outline.
    public static readonly DependencyProperty KeyboardModeProperty = DependencyProperty.RegisterAttached(
        "KeyboardMode", typeof(bool), typeof(MainWindow),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetKeyboardMode(DependencyObject element) => (bool)element.GetValue(KeyboardModeProperty);

    private SettingsZip? archive;
    private Action? confirm;
    private string savedCode = "";
    private IInputElement? previousFocus;
    private GameResult[] games = [];
    private bool LoadingZip => LoadTab.IsChecked == true;

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = typeof(App).Assembly.GetName().Version!.ToString(3);
        RefreshResults();
    }

    private void RefreshResults(bool preserveSelection = false)
    {
        bool empty = LoadingZip && archive == null;
        Empty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ContentPanel.Visibility = Footer.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        RestoreButton.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ApplyButton.Visibility = LoadingZip ? Visibility.Visible : Visibility.Collapsed;
        ActionButton.Visibility = LoadingZip ? Visibility.Collapsed : Visibility.Visible;
        if (!preserveSelection) MainScroll.ScrollToTop();
        ArchiveBar.Visibility = KeepGraphics.Visibility = LoadingZip && !empty ? Visibility.Visible : Visibility.Collapsed;
        CloudButton.Visibility = LoadingZip ? Visibility.Collapsed : Visibility.Visible;
        CodePanel.Visibility = !LoadingZip && savedCode.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (empty)
        {
            InputCode.Reset();
            return;
        }

        var previous = games;
        var scan = GameSearch.Scan();
        if (LoadingZip)
            scan = scan.Where(g => archive?.Games.Any(c => c.Id == g.Game.Id) == true)
                .Select(g => Preview(g, archive!.Games.Single(c => c.Id == g.Game.Id)));
        else
            scan = GameLibrary.Discover(scan);

        games = scan.GroupBy(r => r.Game.Id).Select(group =>
        {
            var options = group.OrderByDescending(g => g.Available).ThenByDescending(g => g.Modified).ToArray();
            if (options.Length == 1) return options[0];
            var choices = options.Select((item, index) => item with { ProfileLabel = $"Профиль {index + 1}" }).ToArray();
            return options[0] with { Choices = choices };
        }).OrderByDescending(g => g.Available).ThenByDescending(g => g.Installed).ToArray();

        for (int i = 0; i < games.Length; i++)
        {
            var game = games[i];
            if (!game.Available) continue;
            if (preserveSelection)
            {
                var old = previous.FirstOrDefault(g => g.Game.Id == game.Game.Id && g.Selected);
                if (old == null) continue;
                if (game.NeedsChoice)
                {
                    var chosen = game.Choices.FirstOrDefault(p => p.Profile == old.Profile && p.Available);
                    if (chosen != null) games[i] = chosen with { Selected = true, Choices = game.Choices };
                }
                else if (old.Profile == game.Profile) game.Selected = true;
            }
            else if (!game.NeedsChoice && LoadingZip && games.Length <= 2) game.Selected = true;
        }

        if (!preserveSelection) SearchBox.Clear();
        var noun = GameResult.Plural(games.Length, "игра", "игры", "игр");
        Heading.Text = LoadingZip ? $"В копии {games.Length} {noun}"
            : $"{(noun == "игра" ? "Доступна" : "Доступно")} {games.Length} {noun}";
        FilterGames();
        UpdateAction();
    }

    private void FilterGames()
    {
        string query = SearchBox.Text.Trim();
        var visible = games.Where(g => g.Game.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            g.Game.Id.Equals(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        Cards.ItemsSource = visible;
        NoGames.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoGames.Text = games.Length == 0
            ? "Не нашли игр и настроек\nЗапустите игру, закройте её и нажмите «Обновить»"
            : "По этому запросу игр не найдено";
    }

    private void Search_Click(object sender, RoutedEventArgs e) => SearchBox.Focus();

    private void Search_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        MainScroll.ScrollToTop();
        FilterGames();
    }

    private static GameResult Preview(GameResult local, GameCopy copy)
    {
        bool available = local.Game.Embark ? local.Options.Found : local.Available;
        HashSet<string>? kinds = null;
        string preview;
        if (!available)
            preview = "Сначала запустите игру на этом ПК, затем закройте её и обновите список";
        else if (local.Game.Embark)
        {
            string mouse = FormatNumber(copy.Options[local.Game.SensitivityKey]);
            preview = $"Чувствительность {mouse}\nГрафика в копии · {copy.Graphics["ResolutionSizeX"]} × {copy.Graphics["ResolutionSizeY"]}";
        }
        else
        {
            var names = copy.Options.Keys.Concat(copy.Graphics.Keys).ToArray();
            kinds = local.Files.Where(f => f.Found || f.CanCreateKeys)
                .Select(f => f.Setting.Kind)
                .Where(kind => names.Any(key => key.StartsWith(kind + "/", StringComparison.Ordinal)))
                .ToHashSet();
            string Category(FileResult file) => file.Setting.Kind switch
            {
                "fortMouse" when !names.Any(k => k.StartsWith("fortMouse/key/", StringComparison.Ordinal)) => "Чувствительность мыши",
                "csKeys" when names.Count(k => k.StartsWith("csKeys/", StringComparison.Ordinal)) == 1 =>
                    copy.Options.GetValueOrDefault("csKeys/layout") == "full" ? "Стандартная раскладка" : "Без назначений",
                _ => file.Setting.Label
            };
            preview = string.Join("\u00a0· ", local.Files.Where(f => kinds.Contains(f.Setting.Kind))
                .Select(Category).Distinct());
            if (copy.Id == "pubg")
            {
                var zoom = new[] { 2, 3, 4, 6, 8, 15 }.Where(n => copy.Options.ContainsKey(PubgScopes.Prefix + $"Scope{n}X"));
                preview += zoom.Any() ? "\nЧувствительность " + string.Join(", ", zoom.Select(n => n + "×"))
                    : "\nБез чувствительности отдельных прицелов";
            }
        }
        return local with { Available = available, Preview = preview, ArchiveKinds = kinds };
    }

    private static string FormatNumber(string value) =>
        double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out double n)
            ? n.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("ru-RU")) : value;

    private void UpdateAction()
    {
        ResultPath.Visibility = Visibility.Collapsed;
        int count = games.Count(g => g.Selected);
        Notice.Foreground = (Brush)FindResource("Muted");
        ApplyButton.IsEnabled = count > 0;
        if (count == 0)
            Notice.Text = games.Any(g => g.Available)
                ? LoadingZip ? "Выберите игры для загрузки настроек" : "Выберите игры для сохранения настроек"
                : "Нет доступных настроек для переноса";
        else if (!LoadingZip)
        {
            string noun = GameResult.Plural(count, "игра", "игры", "игр");
            Notice.Text = $"{(noun == "игра" ? "Выбрана" : "Выбрано")} {count} {noun}";
        }
        else
            Notice.Text = KeepGraphics.IsChecked == true
                ? "Сохраним исходные файлы. Графика и поле зрения останутся прежними"
                : "Сохраним исходные файлы и применим графику и поле зрения из копии";
    }

    private bool HasSelection()
    {
        if (games.Any(g => g.Selected && g.Available)) return true;
        Notice.Foreground = (Brush)FindResource("Error");
        Notice.Text = games.Any(g => g.Available) ? "Сначала выберите хотя бы одну игру" : "Нет доступных настроек для переноса";
        return false;
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Выберите архив SaveDrop", Filter = "Архив SaveDrop (*.zip)|*.zip" };
        if (dialog.ShowDialog(this) != true) return;
        TryOperation(() => ShowArchive(SettingsZip.Open(dialog.FileName), dialog.SafeFileName, dialog.FileName));
    }

    private void ShowArchive(SettingsZip copy, string name, string? path = null)
    {
        archive = copy;
        ZipLabel.Text = name;
        ZipLabel.ToolTip = path;
        KeepGraphics.IsChecked = true;
        InputCode.Reset();
        RefreshResults();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        archive = null;
        RefreshResults();
    }

    private void CloudSave_Click(object sender, RoutedEventArgs e)
    {
        if (!HasSelection()) return;
        ShowDialogPanel("Сохранить в облако",
            "Придумайте код из 8–64 символов или введите прежний. Не используйте пароль от другого сервиса.\n\nЛюбой, кто знает код, сможет загрузить и заменить копию",
            "Сохранить", StartUpload);
        UploadCode.Visibility = Visibility.Visible;
        UploadCode.Reset(savedCode);
        UploadCode.FocusInput();
    }

    private void UploadCode_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        StartUpload();
    }

    private void StartUpload()
    {
        if (!UploadCode.ValidateInput()) return;
        string code = UploadCode.Value.Trim().Normalize();
        Dismiss();
        var selected = games.Where(g => g.Selected).ToArray();
        TryOperation(() => SaveCloud(SettingsZip.Pack(selected), code, false));
    }

    private async void SaveCloud(byte[] zip, string code, bool replace)
    {
        await RunCloud(CloudButton, async () =>
        {
            if (!await Cloud.Upload(zip, code, replace))
            {
                ShowDialogPanel("Обновить облачную копию?",
                    "По этому коду уже есть архив. Новая копия заменит его целиком, включая список игр. Если это не ваш код, нажмите «Отмена» и выберите другой.",
                    "Обновить копию", () => { Dismiss(); SaveCloud(zip, code, true); });
                return;
            }
            savedCode = code;
            CodePanel.Visibility = Visibility.Visible;
            CopyButton.Content = "Копировать";
            ResultPath.Visibility = Visibility.Collapsed;
            Notice.Text = replace ? "Копия обновлена. Код остался прежним." : "Копия сохранена. Запомните код или скопируйте его.";
        });
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(savedCode);
            CopyButton.Content = "Скопировано";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Notice.Text = "Буфер обмена занят. Повторите копирование через несколько секунд.";
        }
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (!InputCode.ValidateInput()) return;
        await RunCloud(DownloadButton, async () =>
            ShowArchive(await Cloud.Download(InputCode.Value), "Облачная копия"));
    }

    private void InputCode_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Workspace.IsEnabled)
        {
            e.Handled = true;
            Download_Click(sender, e);
        }
    }

    private async Task RunCloud(System.Windows.Controls.Button button, Func<Task> action)
    {
        var content = button.Content;
        Workspace.IsEnabled = false;
        button.Content = button == CloudButton ? "Сохраняем…" : "Загружаем…";
        try { await action(); }
        catch (Exception ex) when (IsOperationError(ex))
        {
            ShowError(ex);
        }
        finally
        {
            button.Content = content;
            Workspace.IsEnabled = true;
            if (Empty.IsVisible && !Dialog.IsVisible) InputCode.FocusInput();
        }
    }

    private void Action_Click(object sender, RoutedEventArgs e)
    {
        if (!HasSelection()) return;
        var selected = games.Where(g => g.Selected).ToArray();
        UpdateAction();
        TryOperation(() =>
        {
            if (LoadingZip)
            {
                string? backup = Transfer.Apply(archive!, selected, KeepGraphics.IsChecked == true, LocalBackup.Root, out int skipped);
                Notice.Text = backup == null ? "Настройки уже совпадают. Файлы не изменены."
                                             : "Настройки применены. Исходные файлы сохранены в папке";
                if (skipped > 0)
                    Notice.Text = (backup == null ? "Файлы не изменены" : "Совместимые настройки применены") +
                        $"\nПропущено несовместимых параметров — {skipped}";
                if (backup != null) ShowResult(backup);
            }
            else
            {
                var dialog = new SaveFileDialog
                {
                    Title = "Сохранить настройки SaveDrop", Filter = "Архив ZIP (*.zip)|*.zip",
                    FileName = $"SaveDrop-{DateTime.Now:yyyy-MM-dd-HHmm}.zip", DefaultExt = ".zip"
                };
                if (dialog.ShowDialog(this) != true) return;
                SettingsZip.Save(dialog.FileName, selected);
                Notice.Text = "Архив сохранён";
                ShowResult(dialog.FileName);
            }
        });
    }

    private void ShowResult(string path)
    {
        ResultPath.Text = path;
        ResultPath.Visibility = Visibility.Visible;
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        TryOperation(() =>
        {
            var backup = LocalBackup.Load(LocalBackup.Root, GameSearch.Scan());
            string games = string.Join(", ", backup.Games.Select(g => g.Game.Name));
            string message = $"{games}\nИмпорт от {backup.Created:dd.MM.yyyy в HH:mm}\n\n" +
                "Закройте игры. Изменения, сделанные после импорта в этих файлах, будут потеряны.";
            if (backup.Files.Any(f => f.Data == null))
                message += "\n\nСозданные при импорте файлы привязок клавиш будут удалены.";
            if (backup.Legacy)
                message += "\n\nКопия из старой версии. Проверьте дату и состав копии, особенно если импорт прерывался.";
            ShowDialogPanel("Вернуть прежние настройки?", message, "Восстановить", () => ConfirmRestore(backup));
        });
    }

    private void ConfirmRestore(LocalBackup backup)
    {
        Dismiss();
        TryOperation(() =>
        {
            Transfer.Restore(backup);
            archive = null;
            RefreshResults();
            ShowDialogPanel("Прежние настройки восстановлены",
                "Последний импорт отменён. Можно запускать игры.\n\n" +
                string.Join(", ", backup.Games.Select(g => g.Game.Name)));
        });
    }

    private void ShowDialogPanel(string title, string message, string? actionLabel = null, Action? action = null)
    {
        previousFocus = Keyboard.FocusedElement;
        confirm = action;
        DialogTitle.Text = title;
        DialogText.Text = message;
        ConfirmButton.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
        ConfirmButton.Content = actionLabel;
        DismissButton.Content = action == null ? "Закрыть" : "Отмена";
        Page.IsEnabled = false;
        Dialog.Visibility = Visibility.Visible;
        DismissButton.Focus();
    }

    private void Dismiss()
    {
        confirm = null;
        profileTarget = null;
        ProfileChoices.ItemsSource = null;
        ProfileList.Visibility = Visibility.Collapsed;
        UploadCode.Reset();
        UploadCode.Visibility = Visibility.Collapsed;
        Dialog.Visibility = Visibility.Collapsed;
        Page.IsEnabled = true;
        if (previousFocus is UIElement { IsVisible: true } target) target.Focus();
        else if (Empty.IsVisible) InputCode.FocusInput();
        previousFocus = null;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => confirm?.Invoke();
    private void Dismiss_Click(object sender, RoutedEventArgs e) => Dismiss();

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        SetValue(KeyboardModeProperty, false);
        base.OnPreviewMouseDown(e);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Tab or Key.Enter or Key.Escape ||
            (e.OriginalSource is not (TextBox or PasswordBox) &&
             e.Key is Key.Space or Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown))
            SetValue(KeyboardModeProperty, true);

        if (e.Key != Key.Escape || !Dialog.IsVisible) return;
        Dismiss();
        e.Handled = true;
    }

    private void TryOperation(Action action)
    {
        try { action(); }
        catch (Exception ex) when (IsOperationError(ex)) { ShowError(ex); }
    }

    private static bool IsOperationError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException
            or TaskCanceledException or JsonException or NotSupportedException or System.ComponentModel.Win32Exception
            or System.Security.Cryptography.CryptographicException;

    private void ShowError(Exception ex)
    {
        string message = ex switch
        {
            TransferException => ex.Message,
            HttpRequestException or TaskCanceledException =>
                "Нет связи с облаком. Проверьте интернет или используйте ZIP.",
            System.Security.Cryptography.CryptographicException => "Не удалось обработать защищённую копию.",
            UnauthorizedAccessException => "Нет доступа к файлам. Проверьте права на чтение и запись в папке или обратитесь к администратору клуба.",
            FileNotFoundException or DirectoryNotFoundException => "Файл не найден. Проверьте путь и обновите список игр.",
            EndOfStreamException or InvalidDataException or JsonException or NotSupportedException =>
                "Неподдерживаемый или повреждённый файл. Проверьте архив SaveDrop и версии игр.",
            _ when Transfer.IsLocked(ex) => "Файл занят. Закройте игру и программы, в которых открыт файл, и повторите попытку.",
            IOException => Transfer.FileError(ex, "файл"),
            _ => "Не удалось выполнить операцию. Закройте игры и проверьте доступ к файлам."
        };
        ShowDialogPanel("Не удалось выполнить действие", message);
    }

    private void Selection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: GameResult game } box
            && game.Choices.Length > 1)
        {
            if (box.IsChecked != true)
            {
                int index = Array.IndexOf(games, game);
                if (index >= 0)
                    games[index] = game.Choices[0] with { Choices = game.Choices, ProfileLabel = null, Selected = false };
                FilterGames();
                UpdateAction();
                return;
            }
            box.SetCurrentValue(System.Windows.Controls.CheckBox.IsCheckedProperty, false);
            ShowDialogPanel("Выберите профиль", $"{game.Game.Name} · сверху самые свежие настройки");
            DismissButton.Content = "Отмена";
            ProfileChoices.ItemsSource = game.Choices;
            ProfileList.Visibility = Visibility.Visible;
            profileTarget = game;
        }
        UpdateAction();
    }

    private GameResult? profileTarget;

    private void ChooseProfile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: GameResult choice } || profileTarget == null) return;
        int index = Array.IndexOf(games, profileTarget);
        if (index >= 0)
            games[index] = choice with { Choices = profileTarget.Choices, Selected = true };
        Dismiss();
        FilterGames();
        UpdateAction();
    }
    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) RefreshResults();
    }
    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshResults(preserveSelection: true);
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
