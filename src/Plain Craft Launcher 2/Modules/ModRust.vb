Imports System.Threading.Tasks
Imports PCLCS.Rust

''' <summary>
''' Glue between the Rust edition backend (PCLCS.Rust) and PCL's UI: background jobs shown in the task manager,
''' game launching and window handling. The Java launch flow is not involved.
''' </summary>
Public Module ModRust

    Private IsInitialized As Boolean = False
    ''' <summary>
    ''' Hooks the backend log into PCL's log and listens for the game exiting. Safe to call repeatedly.
    ''' </summary>
    Public Sub RustInit()
        If IsInitialized Then Return
        IsInitialized = True
        RustLog.Sink = Sub(Text) Logger.Info(Text)
        AddHandler RustGame.Exited, Sub(Run) RunInUi(Sub() RustGameExited(Run))
        RunInNewThread(Sub() RustBuild.Detect(), "Rust Detect")
    End Sub

#Region "Jobs"

    ''' <summary>
    ''' The running Rust job (download, prepare or compile), or Nothing.
    ''' </summary>
    Public RustJob As RustProgress = Nothing
    Public RustJobName As String = ""
    ''' <summary>
    ''' The last job started, kept after it ends so its log stays visible.
    ''' </summary>
    Public RustLastJob As RustProgress = Nothing
    Public ReadOnly Property RustJobRunning As Boolean
        Get
            Return RustJob IsNot Nothing
        End Get
    End Property

    ''' <summary>
    ''' Runs a Rust job as a PCL task (shown in the task manager, cancellable there).
    ''' </summary>
    Public Sub RustRunJob(Name As String, Work As Func(Of RustProgress, Task), Optional OnFinished As Action = Nothing)
        If RustJob IsNot Nothing Then
            Hint($"请等待「{RustJobName}」完成后再试！", HintType.Red)
            Return
        End If
        'Claimed on the UI thread, so a second click cannot start another job before the worker runs
        Dim Cancel As New Threading.CancellationTokenSource
        Dim Job As New RustProgress(Cancel.Token)
        RustJob = Job
        RustLastJob = Job
        RustJobName = Name
        Dim Loader As New LoaderTask(Of Integer, Integer)(Name,
            Sub(L)
                    Try
                        Dim Running As Task = Work(Job)
                        Try
                            Do Until Running.IsCompleted
                                If L.IsCanceled Then Cancel.Cancel()
                                L.Progress = If(Job.Progress < 0, -1, Math.Min(0.99, Job.Progress))
                                CType(Running, IAsyncResult).AsyncWaitHandle.WaitOne(150)
                            Loop
                        Catch ex As ThreadInterruptedException
                            'Cancelled from the task manager: stop the job (and its child processes) before leaving
                            Cancel.Cancel()
                            CType(Running, IAsyncResult).AsyncWaitHandle.WaitOne(10000)
                            Throw New OperationCanceledException
                        End Try
                        If Running.IsCanceled OrElse (Running.IsFaulted AndAlso TypeOf Running.Exception.GetBaseException Is OperationCanceledException) Then
                            Throw New OperationCanceledException
                        End If
                        If Running.IsFaulted Then Throw Running.Exception.GetBaseException
                    Finally
                        RustJob = Nothing
                        Cancel.Dispose()
                        RunInUi(AddressOf RustPagesRefresh)
                    End Try
            End Sub)
        Dim Combo As New LoaderCombo(Of Integer)(Name, {Loader}) With {.OnStateChanged =
            Sub(Combo2)
                Select Case Combo2.State
                    Case LoadState.Finished
                        Hint(Name & "成功！", HintType.Green)
                        OnFinished?.Invoke()
                    Case LoadState.Failed
                        'The combo only wraps the task's error; show the actual reason
                        Dim Ex As Exception = If(Loader.Error, Combo2.Error)
                        MyMsgBox(If(Ex Is Nothing, "未知错误", Ex.GetBaseException().Message), Name & "失败", IsWarn:=True)
                    Case LoadState.Canceled
                        Hint(Name & "已取消！", HintType.Blue)
                End Select
                RustPagesRefresh()
            End Sub}
        Combo.Start(0)
        LoaderTaskbarAdd(Combo)
        FrmMain.BtnExtraDownload.ShowRefresh()
        FrmMain.BtnExtraDownload.Ribble()
        RustPagesRefresh()
    End Sub

    ''' <summary>
    ''' Status text of the running job, for the pages' status labels.
    ''' </summary>
    Public Function RustJobStatus() As String
        Dim Job = RustJob
        If Job Is Nothing Then Return ""
        Dim Percent As String = If(Job.Progress >= 0, $"（{Math.Round(Job.Progress * 100)}%）", "")
        Return $"{RustJobName}：{Job.Status}{Percent}"
    End Function

    ''' <summary>
    ''' Downloads Minecraft 26.3 and the Java runtime, then prepares the client's resources.
    ''' </summary>
    Public Sub RustStartDownload(Optional FromMinecraftDir As String = Nothing)
        Dim Build = RustBuild.Detect()
        If Not Build.HasBinaries Then
            MyMsgBox("还没有可用的 Rust 客户端，请先在本页编译客户端，再下载并准备游戏资源。", "无法准备资源")
            Return
        End If
        RustRunJob(RustMinecraft.PrepareTitle, Function(P) RustMinecraft.Run(Build, P, FromMinecraftDir))
    End Sub

    ''' <summary>
    ''' Compiles horizon-client and horizon-prepare with cargo.
    ''' </summary>
    Public Sub RustStartCompile()
        Dim Build = RustBuild.Detect()
        If Build.Root Is Nothing Then
            MyMsgBox("没有找到 Rust 客户端源码（需要包含 research-lock.json 的文件夹）。" & vbCrLf & "请在 Rust → 设置 中指定源码文件夹。", "无法编译")
            Return
        End If
        RustRunJob("编译 Rust 客户端", Function(P) RustCargo.Build(Build, P))
    End Sub

#End Region

#Region "Game"

    ''' <summary>
    ''' Launches the selected instance, optionally straight into a world.
    ''' </summary>
    Public Sub RustLaunch(Instance As RustInstance, World As String)
        If RustGame.Current IsNot Nothing AndAlso RustGame.Current.Running Then
            Hint("Rust 版 Minecraft 已在运行中！", HintType.Red)
            Return
        End If
        Dim Build = RustBuild.Detect()
        RustRunJob("启动 Rust 版 Minecraft",
            Async Function(P As RustProgress) As Task
                Try
                    Await RustGame.Launch(Build, Instance, World, Sub(S) P.Status = S, P.Token)
                Catch ex As ResourcesMissingException
                    RunInUi(Sub()
                                If MyMsgBox(ex.Message & vbCrLf & vbCrLf & "是否现在下载并准备游戏资源？", "游戏资源未准备", "前往下载", "取消") = 1 Then
                                    FrmMain.PageChange(FormMain.PageType.Rust, FormMain.PageSubType.RustDownload)
                                End If
                            End Sub)
                    Throw New OperationCanceledException
                End Try
            End Function,
            AddressOf RustAfterLaunch)
    End Sub

    Private Sub RustAfterLaunch()
        Select Case RustConfig.Current.Visibility
            Case 1
                FrmMain.WindowState = WindowState.Minimized
            Case 2
                FrmMain.Hidden = True
        End Select
    End Sub

    ''' <summary>
    ''' Set when the player closes the game from the launcher, so its exit code is not reported as a crash.
    ''' </summary>
    Public RustKillRequested As Boolean = False

    Private Sub RustGameExited(Run As RustGame)
        If FrmMain.Hidden Then FrmMain.Hidden = False
        RustPagesRefresh()
        Dim Killed = RustKillRequested
        RustKillRequested = False
        'A game that died before its window appeared is reported by the launch task instead
        If Run.ExitCode <> 0 AndAlso Run.WindowShown AndAlso Not Killed Then
            Dim Choice = MyMsgBox(Run.ExitReason(), "Rust 版 Minecraft 异常退出", "确定", "打开日志", If(Run.CrashReport Is Nothing, "", "打开崩溃报告"), IsWarn:=True)
            If Choice = 2 Then RustProc.OpenFile(If(File.Exists(Run.LatestLog), Run.LatestLog, Run.RustInstance.Dir))
            If Choice = 3 AndAlso Run.CrashReport IsNot Nothing Then RustProc.OpenFile(Run.CrashReport)
        End If
    End Sub

#End Region

    ''' <summary>
    ''' Refreshes whichever Rust pages exist.
    ''' </summary>
    Public Sub RustPagesRefresh()
        If FrmRustLaunch IsNot Nothing Then FrmRustLaunch.Reload()
        If FrmRustDownload IsNot Nothing Then FrmRustDownload.Reload()
    End Sub

End Module
