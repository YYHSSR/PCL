Public Class PageSetupSystem


    Private Sub PageSetupSystem_Loaded(sender As Object, e As RoutedEventArgs) Handles Me.Loaded

        'Runs on every load
        PanBack.ScrollToHome()


        'Runs only once
        Static IsLoaded As Boolean = False
        If IsLoaded Then Return
        IsLoaded = True

        AniControlEnabled += 1
        Reload()
        LabLauncherUpdate.Text = $"当前版本 {VersionBaseName}"
        SliderLoad()
        AniControlEnabled -= 1

    End Sub
    Public Sub Reload()
        SettingService.RefreshSettings(Me)
        RefreshCurseForgeStatus()
        RefreshMicrosoftLoginStatus()
    End Sub

    Private Sub RefreshMicrosoftLoginStatus()
        TextMicrosoftClientId.Text = Settings.Get(Of String)("LoginMicrosoftClientId")
        If NormalizeMicrosoftClientId(Environment.GetEnvironmentVariable("PCL_MS_CLIENT_ID")) <> "" Then
            LabMicrosoftLoginStatus.Text = "正在使用环境变量 PCL_MS_CLIENT_ID。"
        ElseIf GetMicrosoftClientId() <> "" Then
            LabMicrosoftLoginStatus.Text = "已配置应用客户端 ID。请返回启动页，选择正版并登录。"
        Else
            LabMicrosoftLoginStatus.Text = "请填写此启动器获准访问 Minecraft 服务的应用客户端 ID。"
        End If
    End Sub

    Private Sub SaveMicrosoftClientId() Handles BtnMicrosoftSave.Click
        Dim ClientId = NormalizeMicrosoftClientId(TextMicrosoftClientId.Text)
        If ClientId = "" Then
            Hint("请输入有效的 Application (client) ID。", HintType.Red)
            Return
        End If
        Settings.Set("LoginMicrosoftClientId", ClientId)
        RefreshMicrosoftLoginStatus()
        Hint("已保存应用客户端 ID。", HintType.Green)
    End Sub

    Private Sub ClearMicrosoftClientId() Handles BtnMicrosoftClear.Click
        Settings.Set("LoginMicrosoftClientId", "")
        RefreshMicrosoftLoginStatus()
    End Sub

    Private Async Sub CheckLauncherUpdate() Handles BtnLauncherUpdate.Click
        BtnLauncherUpdate.IsEnabled = False
        Dim Staged As String = Nothing
        Dim Restarting As Boolean = False
        Try
            LabLauncherUpdate.Text = $"当前版本 {VersionBaseName}，正在检查更新…"
            Dim Update = Await LauncherUpdate.CheckAsync()
            If Update Is Nothing Then
                LabLauncherUpdate.Text = $"当前版本 {VersionBaseName}，未发现可用更新。"
                Return
            End If
            LabLauncherUpdate.Text = $"当前版本 {VersionBaseName}，可更新至 {Update.Version}。"
            If MyMsgBox($"更新到 {Update.Version} 后，启动器会重新打开。", "发现新版本", "更新并重启", "取消") <> 1 Then Return
            LauncherUpdate.CheckIdle()
            LabLauncherUpdate.Text = $"正在下载 {Update.Version}…"
            Staged = Await LauncherUpdate.DownloadAsync(Update)
            LauncherUpdate.CheckIdle()
            LabLauncherUpdate.Text = "已验证更新，正在重启…"
            LauncherUpdate.StartInstaller(Update, Staged)
            Restarting = True
            FrmMain.EndProgram(False)
        Catch ex As Exception
            LabLauncherUpdate.Text = $"更新失败。{ex.Message}"
            Logger.Warn(ex, "启动器更新失败")
        Finally
            If Not Restarting Then
                LauncherUpdate.TryDelete(Staged)
                BtnLauncherUpdate.IsEnabled = True
            End If
        End Try
    End Sub

    Private Sub RefreshCurseForgeStatus()
        Dim HasEnvironmentKey = Not String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PCL_CURSEFORGE_API_KEY"))
        Dim SavedKey = CurseForgeAccess.GetApiKey()
        If HasEnvironmentKey Then
            LabCurseForgeStatus.Visibility = Visibility.Visible
            LabCurseForgeStatus.Text = "正在使用环境变量中的 Key。下面的输入框不会改掉它。"
        ElseIf String.IsNullOrWhiteSpace(SavedKey) Then
            LabCurseForgeStatus.Visibility = Visibility.Visible
            LabCurseForgeStatus.Text = "尚未配置。官方接口没有 Key 会返回 403；备用镜像不可用时就连不上 CurseForge。"
            PasswordCurseForge.Clear()
        Else
            LabCurseForgeStatus.Text = ""
            LabCurseForgeStatus.Visibility = Visibility.Collapsed
            PasswordCurseForge.Password = SavedKey
        End If
    End Sub
    Private Sub SaveCurseForgeKey() Handles BtnCurseForgeSave.Click
        Dim Key = PasswordCurseForge.Password.Trim()
        If String.IsNullOrWhiteSpace(Key) OrElse Key.Contains(vbCr) OrElse Key.Contains(vbLf) Then
            Hint("请输入有效的 CurseForge API Key。", HintType.Red)
            Return
        End If
        Settings.Set("ToolCurseForgeApiKey", Key)
        RefreshCurseForgeStatus()
        Hint("已加密保存。重新搜索即可生效；环境变量中的 Key 优先。", HintType.Green)
    End Sub
    Private Sub ClearCurseForgeKey() Handles BtnCurseForgeClear.Click
        Settings.Set("ToolCurseForgeApiKey", "")
        RefreshCurseForgeStatus()
        Hint("已清除本地 Key。", HintType.Green)
    End Sub
    Private Sub OpenCurseForgeDocs() Handles BtnCurseForgeDocs.Click
        OpenWebsite("https://console.curseforge.com/")
    End Sub
    Private Sub TestCurseForge() Handles BtnCurseForgeTest.Click
        Hint("正在测试 CurseForge……")
        RunInNewThread(Sub()
                           Try
                               DlModRequest("https://api.curseforge.com/v1/games/432")
                               RunInUi(Sub() Hint("CurseForge 连接成功。", HintType.Green))
                           Catch ex As Exception
                               Dim Message = CurseForgeAccess.GetFailureHint(ex)
                               Logger.Warn(ex, "CurseForge 连接测试失败")
                               RunInUi(Sub() Hint(Message, HintType.Red))
                           End Try
                       End Sub, "CurseForge Test")
    End Sub
    Public Sub Reset()
        Try
            SettingService.ResetSettings(Me)
            Logger.Info("已初始化下载与资源设置")
            Hint("已初始化下载与资源设置！", HintType.Green, False)
        Catch ex As Exception
            Logger.Error(ex, "初始化下载与资源设置失败", LogBehavior.Alert)
        End Try
        Reload()
    End Sub

    'Sliders
    Private Sub SliderLoad()
        SliderDownloadThread.GetHintText = Function(v) v + 1
        SliderDownloadSpeed.GetHintText =
        Function(v)
            Select Case v
                Case Is <= 14
                    Return (v + 1) * 0.1 & " M/s"
                Case Is <= 31
                    Return (v - 11) * 0.5 & " M/s"
                Case Is <= 41
                    Return (v - 21) & " M/s"
                Case Else
                    Return "无限制"
            End Select
        End Function
    End Sub
    Private Sub SliderDownloadThread_PreviewChange(sender As Object, e As RouteEventArgs) Handles SliderDownloadThread.PreviewChange
        If SliderDownloadThread.Value < 100 Then Return
        If Not Settings.Get(Of Boolean)("HintDownloadThread") Then
            Settings.Set("HintDownloadThread", True)
            MyMsgBox("如果设置过多的下载线程，可能会导致下载时出现非常严重的卡顿。" & vbCrLf &
                     "一般设置 64 线程即可满足大多数下载需求，除非你知道你在干什么，否则不建议设置更多的线程数！", "警告", "我知道了", IsWarn:=True)
        End If
    End Sub

End Class
