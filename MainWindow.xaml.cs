using Microsoft.Win32;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;

namespace SaveDrop;

public partial class MainWindow : Window
{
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
        if (!preserveSelection) MainScroll.ScrollToTop();
        ArchiveBar.Visibility = KeepGraphics.Visibility = LoadingZip && !empty ? Visibility.Visible : Visibility.Collapsed;
        CloudButton.Visibility = LoadingZip ? Visibility.Collapsed : Visibility.Visible;
        CodePanel.Visibility = !LoadingZip && savedCode.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Heading.Text = empty ? "Загрузить настройки" : "Выберите игры";
        RefreshButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (empty) InputCode.FocusInput();

        var previous = games;
        games = GameSearch.Scan().ToArray();
        if (LoadingZip)
        {
            games = games.Where(g => archive?.Games.Any(c => c.Id == g.Game.Id) == true)
                         .Select(g => Preview(g, archive!.Games.Single(c => c.Id == g.Game.Id))).ToArray();
        }
        if (preserveSelection)
        {
            foreach (var game in games)
                if (previous.Any(g => g.Game.Id == game.Game.Id && g.Available && !g.Selected))
                    game.Selected = false;
        }
        Cards.ItemsSource = games;
        UpdateAction();
    }

    private static GameResult Preview(GameResult local, GameCopy copy)
    {
        bool available = local.Options.Found;
        string mouse = copy.Options[local.Game.SensitivityKey];
        string resolution = $"{copy.Graphics["ResolutionSizeX"]} × {copy.Graphics["ResolutionSizeY"]}";
        string preview = available
            ? $"Клавиатура и мышь  ·  Чувствительность {FormatNumber(mouse)}\n" +
              $"Прицел, звук и интерфейс\nГрафика в копии  ·  {resolution}"
            : "Запустите игру на этом ПК, затем закройте её и нажмите «Обновить».";
        return local with { FromArchive = true, Available = available, Selected = available, Preview = preview };
    }

    private static string FormatNumber(string value) =>
        double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out double n)
            ? n.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("ru-RU")) : value;

    private void UpdateAction()
    {
        ResultPath.Visibility = Visibility.Collapsed;
        bool selected = games.Any(g => g.Selected);
        ActionButton.IsEnabled = CloudButton.IsEnabled = selected;
        if (!selected)
            Notice.Text = games.Any(g => g.Available) ? "Выберите хотя бы одну игру" : "Нет доступных игр. Запустите игру и закройте её";
        else if (!LoadingZip)
            Notice.Text = "Закройте игры перед сохранением\nНастройки геймпада останутся на этом ПК";
        else
            Notice.Text = KeepGraphics.IsChecked == true
                ? "Сохраним исходные файлы. Графика и поле зрения останутся прежними"
                : "Сохраним исходные файлы и применим графику и поле зрения из копии";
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
        var selected = games.Where(g => g.Selected).ToArray();
        UpdateAction();
        TryOperation(() =>
        {
            if (LoadingZip)
            {
                string? backup = Transfer.Apply(archive!, selected, KeepGraphics.IsChecked == true, LocalBackup.Root);
                Notice.Text = backup == null ? "Настройки уже совпадают. Файлы не изменены."
                                             : "Настройки применены. Исходные файлы сохранены в папке";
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

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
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

    private void Selection_Click(object sender, RoutedEventArgs e) => UpdateAction();
    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) RefreshResults();
    }
    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshResults(preserveSelection: true);
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
