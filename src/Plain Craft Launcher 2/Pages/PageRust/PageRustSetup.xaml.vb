Imports PCLCS.Rust

Public Class PageRustSetup

    Private IsFilling As Boolean = False

    Private Sub PageRustSetup_Loaded(sender As Object, e As RoutedEventArgs) Handles Me.Loaded
        PanBack.ScrollToHome()
        IsFilling = True
        Try
            Dim c = RustConfig.Current
            ComboWindow.SelectedIndex = Math.Max(0, Math.Min(2, c.WindowMode))
            TextWidth.Text = c.WindowWidth
            TextHeight.Text = c.WindowHeight
            ComboVisibility.SelectedIndex = Math.Max(0, Math.Min(2, c.Visibility))
            ComboPriority.SelectedIndex = Math.Max(0, Math.Min(2, c.Priority))
            SliderThreads.Value = Math.Max(1, Math.Min(128, c.Threads)) - 1
            LabThreads.Text = c.Threads
            TextSource.Text = c.SourceRoot
            TextCargo.Text = c.CargoPath
            LabData.Text = $"Rust 版的游戏文件、实例与设置保存在：{RustPaths.Data}" & vbCrLf & "与 Java 版的 .minecraft-java 文件夹相互独立。"
        Finally
            IsFilling = False
        End Try
        RefreshEnabled()
    End Sub

    Private Sub RefreshEnabled()
        TextWidth.IsEnabled = ComboWindow.SelectedIndex = 1
        TextHeight.IsEnabled = ComboWindow.SelectedIndex = 1
    End Sub

    Private Sub Save() Handles ComboWindow.SelectionChanged, TextWidth.TextChanged, TextHeight.TextChanged,
            ComboVisibility.SelectionChanged, ComboPriority.SelectionChanged, TextSource.TextChanged, TextCargo.TextChanged
        If IsFilling OrElse Not IsLoaded Then Return
        Dim c = RustConfig.Current
        c.WindowMode = Math.Max(0, ComboWindow.SelectedIndex)
        Dim Width, Height As Integer
        If Integer.TryParse(TextWidth.Text, Width) AndAlso Width >= 640 Then c.WindowWidth = Width
        If Integer.TryParse(TextHeight.Text, Height) AndAlso Height >= 360 Then c.WindowHeight = Height
        c.Visibility = Math.Max(0, ComboVisibility.SelectedIndex)
        c.Priority = Math.Max(0, ComboPriority.SelectedIndex)
        c.SourceRoot = TextSource.Text.Trim()
        c.CargoPath = TextCargo.Text.Trim()
        c.Save()
        RefreshEnabled()
    End Sub

    Private Sub SliderThreads_Change(sender As Object, user As Boolean) Handles SliderThreads.Change
        LabThreads.Text = SliderThreads.Value + 1
        If IsFilling OrElse Not IsLoaded Then Return
        RustConfig.Current.Threads = SliderThreads.Value + 1
        RustConfig.Current.Save()
    End Sub

    Private Sub BtnSource_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnSource.Click
        Dim Folder = Dialogs.SelectFolder("选择 Rust 客户端源码文件夹（包含 research-lock.json）", False).FirstOrDefault()
        If String.IsNullOrEmpty(Folder) Then Return
        If Not IO.File.Exists(IO.Path.Combine(Folder, "research-lock.json")) Then
            Hint("该文件夹中没有 research-lock.json，不是 Rust 客户端源码文件夹！", HintType.Red)
            Return
        End If
        TextSource.Text = Folder
        RustBuild.Detect()
        RustPagesRefresh()
    End Sub

    Private Sub BtnCargo_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnCargo.Click
        Dim File = Dialogs.SelectFile("选择 cargo.exe", False, filter:="cargo.exe|cargo.exe").FirstOrDefault()
        If String.IsNullOrEmpty(File) Then Return
        TextCargo.Text = File
    End Sub

End Class
