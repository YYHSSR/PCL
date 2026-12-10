Imports PCLCS.Rust

Public Class PageRustDownload

    Private WithEvents Timer As New Threading.DispatcherTimer With {.Interval = TimeSpan.FromMilliseconds(400)}

    Private Sub PageRustDownload_Loaded(sender As Object, e As RoutedEventArgs) Handles Me.Loaded
        PanBack.ScrollToHome()
        Reload()
        Timer.Start()
    End Sub
    Private Sub PageRustDownload_Unloaded(sender As Object, e As RoutedEventArgs) Handles Me.Unloaded
        Timer.Stop()
    End Sub

    ''' <summary>
    ''' Re-checks the build, the downloaded files and the resources in the background.
    ''' </summary>
    Public Sub Reload()
        RefreshJob()
        RunInNewThread(
        Sub()
            Dim Build As RustBuild = Nothing, Status As RustMinecraft.Status = Nothing, Cargo As String = Nothing
            Try
                Build = RustBuild.Detect()
                Cargo = RustCargo.Find()
                Status = RustMinecraft.Inspect(Build).GetAwaiter().GetResult()
            Catch ex As Exception
                Logger.Warn(ex, "检查 Rust 下载状态失败")
            End Try
            RunInUi(Sub() ShowStatus(Build, Status, Cargo))
        End Sub, "Rust Download Status")
    End Sub

    Private Shared Function Mark(Ok As Boolean, Optional Text As String = Nothing) As String
        Return If(Ok, "√ " & If(Text, "已就绪"), "× " & If(Text, "缺失"))
    End Function

    Private Sub ShowStatus(Build As RustBuild, Status As RustMinecraft.Status, Cargo As String)
        If Build Is Nothing Then Return
        LabBuild.Text = Build.Describe()
        LabSource.Text = If(Build.Root, "未找到（可在 Rust → 设置 中指定）")
        LabCargo.Text = If(Cargo, "未找到（需要安装 Rust 工具链，或在 Rust → 设置 中指定 cargo.exe）")
        BtnSourceFolder.IsEnabled = Build.Root IsNot Nothing
        If Status Is Nothing Then Return
        LabVersionJson.Text = Mark(Status.VersionJson)
        LabJars.Text = If(Status.ClientJar AndAlso Status.ServerJar, Mark(True),
            Mark(False, If(Status.ClientJar, "缺少服务端", If(Status.ServerJar, "缺少客户端", "缺失"))))
        LabJava.Text = If(Status.Java, Mark(True, Status.JavaHome), Mark(False, "未找到，将自动下载"))
        LabResources.Text = If(Status.Resources, Mark(True, "已准备完成"),
            Mark(False, If(Build.HasBinaries, RustText.FirstLine(If(Status.ResourceDetail, "尚未准备")), "需要先编译客户端")))
    End Sub

    ''' <summary>
    ''' Shows the running (or last) job's status and log tail.
    ''' </summary>
    Private Sub RefreshJob() Handles Timer.Tick
        Dim Running = RustJobRunning
        BtnDownload.IsEnabled = Not Running
        BtnFromMinecraft.IsEnabled = Not Running
        BtnCompile.IsEnabled = Not Running
        Dim Job = RustLastJob
        If Job Is Nothing Then
            CardLog.Visibility = Visibility.Collapsed
            Return
        End If
        CardLog.Visibility = Visibility.Visible
        LabJob.Text = If(Running, RustJobStatus(), "上一个任务：" & RustJobName)
        Dim Lines = Job.LogLines()
        LabLog.Text = String.Join(vbLf, Lines.Skip(Math.Max(0, Lines.Length - 14)))
    End Sub

    Private Sub BtnDownload_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnDownload.Click
        RustStartDownload()
    End Sub

    Private Sub BtnFromMinecraft_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnFromMinecraft.Click
        Dim Folder = Dialogs.SelectFolder("选择已安装 Minecraft 26.3 的 .minecraft 文件夹", False).FirstOrDefault()
        If String.IsNullOrEmpty(Folder) Then Return
        If Not IO.File.Exists(IO.Path.Combine(Folder, "versions", "26.3", "26.3.json")) Then
            Hint("该文件夹中没有 Minecraft 26.3（缺少 versions\26.3\26.3.json）！", HintType.Red)
            Return
        End If
        RustStartDownload(Folder)
    End Sub

    Private Sub BtnDataFolder_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnDataFolder.Click
        IO.Directory.CreateDirectory(RustPaths.Data)
        RustProc.OpenFolder(RustPaths.Data)
    End Sub

    Private Sub BtnCompile_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnCompile.Click
        If RustGame.Current IsNot Nothing AndAlso RustGame.Current.Running Then
            Hint("请先关闭正在运行的 Rust 版 Minecraft，再编译客户端！", HintType.Red)
            Return
        End If
        RustStartCompile()
    End Sub

    Private Sub BtnSourceFolder_Click(sender As Object, e As MouseButtonEventArgs) Handles BtnSourceFolder.Click
        Dim Root = RustBuild.Current.Root
        If Root IsNot Nothing Then RustProc.OpenFolder(Root)
    End Sub

End Class
