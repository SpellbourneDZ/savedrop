using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SaveDrop;

public partial class CodeBox : UserControl
{
    public CodeBox() => InitializeComponent();

    public string Value => HiddenCode.Visibility == Visibility.Visible ? HiddenCode.Password : VisibleCode.Text;

    public void Reset(string value = "")
    {
        SetVisible(false, value);
    }

    public void FocusInput()
    {
        if (HiddenCode.Visibility == Visibility.Visible) HiddenCode.Focus();
        else VisibleCode.Focus();
    }

    private void Changed(object sender, RoutedEventArgs e)
    {
        if (Feedback == null) return;
        string value = Value;
        Hint.Visibility = value.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        Feedback.Text = value.Length == 0 ? "" : Cloud.CodeProblem(value) ?? "";
    }

    public bool ValidateInput()
    {
        Feedback.Text = Cloud.CodeProblem(Value) ?? "";
        if (Feedback.Text.Length == 0) return true;
        FocusInput();
        return false;
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        SetVisible(HiddenCode.Visibility == Visibility.Visible, Value);
        FocusInput();
    }

    private void SetVisible(bool show, string value)
    {
        HiddenCode.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        VisibleCode.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        HiddenCode.Password = show ? "" : value;
        VisibleCode.Text = show ? value : "";
        VisibleCode.CaretIndex = VisibleCode.Text.Length;
        Reveal.Content = show ? "\uED1A" : "\uE7B3";
        Reveal.ToolTip = show ? "Скрыть код" : "Показать код";
        AutomationProperties.SetName(Reveal, (string)Reveal.ToolTip);
        Hint.Visibility = value.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        Feedback.Text = value.Length == 0 ? "" : Cloud.CodeProblem(value) ?? "";
    }
}
