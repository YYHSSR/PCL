Imports PCLCS.Rust

Public Class PageRustInstance

    Private IsFilling As Boolean = False
    Private Instance As RustInstance

    Private Sub PageRustInstance_Loaded(sender As Object, e As RoutedEventArgs) Handles Me.Loaded
        PanBack.ScrollToHome()
        Reload()
    End Sub

    Public Sub Reload()
        IsFilling = True
        Try
            ComboInstance.Items.Clear()
            Dim Selected = RustInstance.Selected
            For Each Item In RustInstance.All()
                Dim ComboItem As New MyComboBoxItem With {.Content = Item.Name, .Tag = Item}
                ComboInstance.Items.Add(ComboItem)
                If Item.Name = Selected.Name Then ComboInstance.SelectedItem = ComboItem
            Next
            Instance = Selected
            FillInstance()
        Catch ex As Exception
            Logger.Error(ex, "刷新 Rust 实例页失败", LogBehavior.Toast)
        Finally
            IsFilling = False
        End Try
        FillContent()
    End Sub

    Private Sub FillInstance()
        If Instance Is Nothing Then Return
        LabInstance.Text = $"位置：{Instance.Dir}" & vbCrLf &
            $"存档 {Instance.Worlds().Count} 个 · 上次游玩：{If(Instance.LastPlayed = Date.MinValue, "从未", RustText.Ago(Instance.LastPlayed))}"
        CheckGlobal.Checked = Instance.UseGlobal
        ComboWindow.SelectedIndex = Math.Max(0, Math.Min(2, Instance.WindowMode))
        TextWidth.Text = Instance.WindowWidth
        TextHeight.Text = Instance.WindowHeight
        RefreshWindowEnabled()
    End Sub

    Private Sub RefreshWindowEnabled()
        PanWindow.IsEnabled = Not CheckGlobal.Checked
        PanWindow.Opacity = If(CheckGlobal.Checked, 0.5, 1)
        TextWidth.IsEnabled = ComboWindow.SelectedIndex = 1
        TextHeight.IsEnabled = ComboWindow.SelectedIndex = 1
    End Sub

#Region "Instances"

    Private Sub ComboInstance_SelectionChanged(sender As Object, e As SelectionChangedEventArgs) Handles ComboInstance.SelectionChanged
        If IsFilling Then Return
        Dim Item = TryCast(ComboInstance.SelectedItem, MyComboBoxItem)
        If Item Is Nothing Then Return
        Instance = Item.Tag
        RustConfig.Current.LastInstance = Instance.Name
        RustConfig.Current.Save()
        IsFilling = True
        FillInstance()
        IsFilling = False
        FillContent()
        If FrmRustLaunch IsNot Nothing Then FrmRustLaunch.Reload()
    End Sub

    Private Function AskName(Title As String, DefaultName As String) As String
        Return MyMsgBoxInput(Title, "实例名会作为文件夹名使用。", DefaultName,
            New ObjectModel.Collection(Of Validate) From {New ValidateFolderName(RustPaths.Instances, False)})
    End Function

    Private Sub BtnCreate_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnCreate.Click
        Dim Name = AskName("新建实例", "新实例")
        If String.IsNullOrWhiteSpace(Name) Then Return
        Try
            Dim Created = RustInstance.Create(Name)
            RustConfig.Current.LastInstance = Created.Name
            RustConfig.Current.Save()
            Hint($"已创建实例「{Name}」！", HintType.Green)
        Catch ex As Exception
            Logger.Error(ex, "创建 Rust 实例失败", LogBehavior.Alert)
        End Try
        Reload()
        If FrmRustLaunch IsNot Nothing Then FrmRustLaunch.Reload()
    End Sub

    Private Sub BtnRename_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnRename.Click
        If Instance Is Nothing OrElse IsInstanceRunning() Then Return
        Dim Name = AskName("重命名实例", Instance.Name)
        If String.IsNullOrWhiteSpace(Name) OrElse Name = Instance.Name Then Return
        Try
            Instance.Rename(Name)
            Hint("实例已重命名！", HintType.Green)
        Catch ex As Exception
            Logger.Error(ex, "重命名 Rust 实例失败", LogBehavior.Alert)
        End Try
        Reload()
        If FrmRustLaunch IsNot Nothing Then FrmRustLaunch.Reload()
    End Sub

    Private Sub BtnDelete_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnDelete.Click
        If Instance Is Nothing OrElse IsInstanceRunning() Then Return
        If MyMsgBox($"确定要删除实例「{Instance.Name}」吗？" & vbCrLf & "它的存档、资源包和模组会一起移入回收站。", "删除实例", "删除", "取消", IsWarn:=True) <> 1 Then Return
        Try
            Instance.Delete()
            Hint($"已将实例「{Instance.Name}」移入回收站！", HintType.Green)
        Catch ex As Exception
            Logger.Error(ex, "删除 Rust 实例失败", LogBehavior.Alert)
        End Try
        Reload()
        If FrmRustLaunch IsNot Nothing Then FrmRustLaunch.Reload()
    End Sub

    Private Sub BtnFolder_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnFolder.Click
        If Instance IsNot Nothing Then RustProc.OpenFolder(Instance.Dir)
    End Sub

    Private Function IsInstanceRunning() As Boolean
        Dim Run = RustGame.Current
        If Run IsNot Nothing AndAlso Run.Running AndAlso Run.RustInstance.Name = Instance.Name Then
            Hint("该实例正在运行，请先关闭游戏！", HintType.Red)
            Return True
        End If
        Return False
    End Function

#End Region

#Region "Window settings"

    Private Sub SaveWindow() Handles CheckGlobal.Change, ComboWindow.SelectionChanged, TextWidth.TextChanged, TextHeight.TextChanged
        If IsFilling OrElse Instance Is Nothing Then Return
        Instance.UseGlobal = CheckGlobal.Checked
        Instance.WindowMode = Math.Max(0, ComboWindow.SelectedIndex)
        Dim Width, Height As Integer
        If Integer.TryParse(TextWidth.Text, Width) AndAlso Width >= 640 Then Instance.WindowWidth = Width
        If Integer.TryParse(TextHeight.Text, Height) AndAlso Height >= 360 Then Instance.WindowHeight = Height
        Try
            Instance.Save()
        Catch ex As Exception
            Logger.Warn(ex, "保存 Rust 实例设置失败")
        End Try
        RefreshWindowEnabled()
    End Sub

#End Region

#Region "Content"

    Private ReadOnly Property Kind As String
        Get
            Return CType(ComboKind.SelectedItem, MyComboBoxItem)?.Tag
        End Get
    End Property

    Private Sub ComboKind_SelectionChanged(sender As Object, e As SelectionChangedEventArgs) Handles ComboKind.SelectionChanged
        If IsLoaded Then FillContent()
    End Sub

    Private Sub FillContent()
        PanContent.Children.Clear()
        If Instance Is Nothing OrElse Kind Is Nothing Then Return
        Try
            If Kind = "saves" Then
                For Each World In Instance.Worlds()
                    Dim CurrentWorld = World
                    Dim Item As New MyListItem With {.Title = World.Folder, .Info = "上次游玩：" & RustText.Ago(World.LastPlayed), .Height = 42, .Type = MyListItem.CheckType.Clickable}
                    AddHandler Item.Click, Sub() RustProc.OpenFolder(CurrentWorld.Path)
                    Item.Buttons = {MakeButton(Logo.IconButtonOpen, "打开文件夹", Sub() RustProc.OpenFolder(CurrentWorld.Path)),
                                    MakeButton(Logo.IconButtonDelete, "删除", Sub() RemoveContent(New RustInstance.ContentFile With {.Name = CurrentWorld.Folder, .Path = CurrentWorld.Path, .IsFolder = True}))}
                    PanContent.Children.Add(Item)
                Next
            Else
                For Each File In Instance.Content(Kind)
                    Dim CurrentFile = File
                    Dim Info = If(File.Enabled, "已启用", "已禁用") & " · " & If(File.IsFolder, "文件夹", RustText.Size(File.Size)) & " · " & RustText.Ago(File.Modified)
                    Dim Item As New MyListItem With {.Title = File.Name, .Info = Info, .Height = 42, .Type = MyListItem.CheckType.Clickable, .Opacity = If(File.Enabled, 1, 0.55)}
                    AddHandler Item.Click, Sub() ToggleContent(CurrentFile)
                    Item.Buttons = {MakeButton(Logo.IconButtonOpen, "在文件夹中显示", Sub() OpenExplorer(CurrentFile.Path)),
                                    MakeButton(Logo.IconButtonDelete, "删除", Sub() RemoveContent(CurrentFile))}
                    PanContent.Children.Add(Item)
                Next
            End If
        Catch ex As Exception
            Logger.Error(ex, "读取 Rust 实例内容失败", LogBehavior.Toast)
        End Try
        LabContentEmpty.Visibility = If(PanContent.Children.Count = 0, Visibility.Visible, Visibility.Collapsed)
    End Sub

    Private Shared Function MakeButton(Icon As String, Tip As String, Action As Action) As MyIconButton
        Dim Button As New MyIconButton With {.Logo = Icon, .ToolTip = Tip, .LogoScale = 1}
        AddHandler Button.Click, Sub() Action()
        Return Button
    End Function

    Private Sub ToggleContent(File As RustInstance.ContentFile)
        If IsInstanceRunning() Then Return
        Try
            Instance.SetEnabled(Kind, File, Not File.Enabled)
        Catch ex As Exception
            Logger.Error(ex, "切换内容启用状态失败", LogBehavior.Alert)
        End Try
        FillContent()
    End Sub

    Private Sub RemoveContent(File As RustInstance.ContentFile)
        If IsInstanceRunning() Then Return
        If MyMsgBox($"确定要删除「{File.Name}」吗？它会被移入回收站。", "删除确认", "删除", "取消", IsWarn:=True) <> 1 Then Return
        Try
            Instance.Remove(File)
        Catch ex As Exception
            Logger.Error(ex, "删除内容失败", LogBehavior.Alert)
        End Try
        FillContent()
    End Sub

    Private Sub BtnImport_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnImport.Click
        If Instance Is Nothing Then Return
        If Kind = "saves" Then
            Dim Folders = Dialogs.SelectFolder("选择要导入的存档文件夹", True)
            If Not Folders.Any() Then Return
            Try
                Hint($"已导入 {Instance.Import("saves", Folders)} 个存档！同名存档会另存。", HintType.Green)
            Catch ex As Exception
                Logger.Warn(ex, "导入 Rust 存档失败")
                Hint("导入存档失败：" & ex.Message, HintType.Red)
            End Try
        Else
            Dim Files = Dialogs.SelectFile("选择要导入的文件", True)
            If Not Files.Any() Then Return
            Hint($"已导入 {Instance.Import(Kind, Files)} 个文件！", HintType.Green)
        End If
        FillContent()
    End Sub

    Private Sub BtnKindFolder_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnKindFolder.Click
        If Instance Is Nothing OrElse Kind Is Nothing Then Return
        Dim Folder = IO.Path.Combine(Instance.Dir, Kind)
        IO.Directory.CreateDirectory(Folder)
        RustProc.OpenFolder(Folder)
    End Sub

#End Region

End Class
