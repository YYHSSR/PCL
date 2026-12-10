Imports PCLCS.Rust

Public Class PageRustLaunch

    Private IsFilling As Boolean = False
    Private WithEvents Timer As New Threading.DispatcherTimer With {.Interval = TimeSpan.FromMilliseconds(300)}

    Private Sub PageRustLaunch_Loaded(sender As Object, e As RoutedEventArgs) Handles Me.Loaded
        PanBack.ScrollToHome()
        Reload()
        CheckStatus()
        Timer.Start()
    End Sub
    Private Sub PageRustLaunch_Unloaded(sender As Object, e As RoutedEventArgs) Handles Me.Unloaded
        Timer.Stop()
    End Sub

    ''' <summary>
    ''' Refills the inputs and the running state from the current Rust settings.
    ''' </summary>
    Public Sub Reload()
        IsFilling = True
        Try
            If Not TextName.IsKeyboardFocusWithin Then TextName.Text = RustConfig.Current.PlayerName
            ComboInstance.Items.Clear()
            Dim Selected = RustInstance.Selected
            For Each Instance In RustInstance.All()
                Dim Item As New MyComboBoxItem With {.Content = Instance.Name, .Tag = Instance}
                ComboInstance.Items.Add(Item)
                If Instance.Name = Selected.Name Then ComboInstance.SelectedItem = Item
            Next
            FillWorlds()
        Catch ex As Exception
            Logger.Error(ex, "刷新 Rust 启动页失败", LogBehavior.Toast)
        Finally
            IsFilling = False
        End Try
        RefreshRunning()
    End Sub

    Private Sub FillWorlds()
        ComboWorld.Items.Clear()
        ComboWorld.Items.Add(New MyComboBoxItem With {.Content = "不进入存档（打开主菜单）", .Tag = Nothing})
        Dim Instance = SelectedInstance()
        If Instance IsNot Nothing Then
            For Each World In Instance.Worlds()
                ComboWorld.Items.Add(New MyComboBoxItem With {.Content = $"{World.Folder}（{RustText.Ago(World.LastPlayed)}）", .Tag = World.Folder})
            Next
        End If
        ComboWorld.SelectedIndex = 0
    End Sub

    Private Function SelectedInstance() As RustInstance
        Dim Item = TryCast(ComboInstance.SelectedItem, MyComboBoxItem)
        Return If(Item Is Nothing, Nothing, TryCast(Item.Tag, RustInstance))
    End Function

    ''' <summary>
    ''' Updates the launch button and the running card; runs on a timer while the page is shown.
    ''' </summary>
    Private Sub RefreshRunning() Handles Timer.Tick
        Dim Run = RustGame.Current
        Dim IsRunning = Run IsNot Nothing AndAlso Run.Running
        CardRunning.Visibility = If(IsRunning, Visibility.Visible, Visibility.Collapsed)
        If IsRunning Then
            Dim Minutes = Math.Floor((Date.Now - Run.StartTime).TotalMinutes)
            LabRunning.Text = $"实例「{Run.RustInstance.Name}」{If(Run.World Is Nothing, "", $"，存档「{Run.World}」")}，已运行 {Minutes} 分钟。"
        End If
        BtnLaunch.IsEnabled = Not IsRunning AndAlso Not RustJobRunning
        If RustJobRunning Then
            LabLaunch.Text = RustJobStatus()
        ElseIf IsRunning Then
            LabLaunch.Text = "游戏正在运行"
        Else
            LabLaunch.Text = "离线模式 · " & If(SelectedInstance()?.Name, "")
        End If
    End Sub

    ''' <summary>
    ''' Checks the client build and the game resources in the background.
    ''' </summary>
    Private Sub CheckStatus()
        LabData.Text = RustPaths.Data
        RunInNewThread(
        Sub()
            Dim BuildText As String, ResourceText As String, Warning As String = Nothing
            Try
                Dim Build = RustBuild.Detect()
                BuildText = Build.Describe()
                If Not Build.HasBinaries Then
                    ResourceText = "需要先编译客户端"
                    Warning = "尚未编译 Rust 客户端。请前往 Rust → 下载与编译，先编译客户端，再下载并准备游戏资源。"
                Else
                    Dim Status = RustMinecraft.Inspect(Build).GetAwaiter().GetResult()
                    If Status.Resources Then
                        ResourceText = "已准备完成"
                    ElseIf Status.AllFiles Then
                        ResourceText = "游戏文件已下载，资源尚未准备"
                        Warning = "游戏资源尚未准备。请前往 Rust → 下载与编译，点击「下载并准备」。"
                    Else
                        ResourceText = "尚未下载 Minecraft " & Build.Version
                        Warning = "尚未下载游戏文件。请前往 Rust → 下载与编译，点击「下载并准备」。"
                    End If
                End If
            Catch ex As Exception
                Logger.Warn(ex, "检查 Rust 客户端状态失败")
                BuildText = "检查失败：" & ex.Message
                ResourceText = "未知"
            End Try
            RunInUi(
            Sub()
                LabBuild.Text = BuildText
                LabResources.Text = ResourceText
                HintState.Text = If(Warning, "")
                HintState.Visibility = If(Warning Is Nothing, Visibility.Collapsed, Visibility.Visible)
            End Sub)
        End Sub, "Rust Status")
    End Sub

#Region "Inputs"

    Private Sub TextName_TextChanged(sender As Object, e As TextChangedEventArgs) Handles TextName.TextChanged
        If IsFilling Then Return
        RustConfig.Current.PlayerName = TextName.Text.Trim()
        RustConfig.Current.Save()
    End Sub

    Private Sub ComboInstance_SelectionChanged(sender As Object, e As SelectionChangedEventArgs) Handles ComboInstance.SelectionChanged
        If IsFilling Then Return
        Dim Instance = SelectedInstance()
        If Instance Is Nothing Then Return
        RustConfig.Current.LastInstance = Instance.Name
        RustConfig.Current.Save()
        IsFilling = True
        FillWorlds()
        IsFilling = False
        RefreshRunning()
    End Sub

#End Region

#Region "Buttons"

    Private Sub BtnLaunch_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnLaunch.Click
        Dim Name = TextName.Text.Trim()
        If Name <> "" AndAlso Not RegularExpressions.Regex.IsMatch(Name, "^[A-Za-z0-9_]{3,16}$") Then
            Hint("玩家名称只能包含 3~16 个英文字母、数字或下划线！", HintType.Red)
            Return
        End If
        Dim Instance = SelectedInstance()
        If Instance Is Nothing Then Return
        Dim World = TryCast(CType(ComboWorld.SelectedItem, MyComboBoxItem)?.Tag, String)
        RustLaunch(Instance, World)
        RefreshRunning()
    End Sub

    Private Sub BtnKill_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnKill.Click
        If MyMsgBox("确定要强制关闭正在运行的 Rust 版 Minecraft 吗？未保存的进度可能丢失。", "关闭游戏", "关闭", "取消", IsWarn:=True) <> 1 Then Return
        RustKillRequested = True
        RustGame.Current?.Kill()
    End Sub

    Private Sub BtnRunningFolder_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnRunningFolder.Click
        Dim Run = RustGame.Current
        If Run IsNot Nothing Then RustProc.OpenFolder(Run.RustInstance.Dir)
    End Sub

    Private Sub BtnGoDownload_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnGoDownload.Click
        FrmMain.PageChange(FormMain.PageType.Rust, FormMain.PageSubType.RustDownload)
    End Sub

    Private Sub BtnRefresh_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnRefresh.Click
        Reload()
        CheckStatus()
    End Sub

#End Region

End Class
