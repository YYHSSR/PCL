Imports System.Globalization
Imports System.Net.Http
Imports System.Security.Cryptography
Imports System.Text.RegularExpressions
Imports System.Threading.Tasks
Imports Newtonsoft.Json.Linq

Friend Module LauncherUpdate
    Private Const Repository As String = "YYHSSR/PCL"
    Private Const AssetName As String = "PCL-YYH.exe"
    Private Const LegacyProductName As String = "PCL YYH Launcher"
    Private Const MaxAssetBytes As Long = 64L * 1024 * 1024
    Private ReadOnly CurrentVersion As Version = Version.Parse(VersionBaseName)
    Private ReadOnly WorkerCache As String = Path.Combine(Path.GetTempPath(), "PCL-YYH-Updates")

    Friend NotInheritable Class Release
        Friend ReadOnly Version As Version
        Friend ReadOnly DownloadUrl As Uri
        Friend ReadOnly Hash As String
        Friend ReadOnly Size As Long

        Friend Sub New(Version As Version, DownloadUrl As Uri, Hash As String, Size As Long)
            Me.Version = Version
            Me.DownloadUrl = DownloadUrl
            Me.Hash = Hash
            Me.Size = Size
        End Sub
    End Class

    Friend Async Function CheckAsync() As Task(Of Release)
        Using Client = CreateClient()
            Dim Best As Release = Nothing
            Dim Page As Integer = 1
            Do
                Dim Endpoint = $"https://api.github.com/repos/{Repository}/releases?per_page=100&page={Page}"
                Dim Releases = JArray.Parse(Await Client.GetStringAsync(Endpoint).ConfigureAwait(False))
                Dim Match = FindUpdate(Releases, If(Best?.Version, CurrentVersion))
                If Match IsNot Nothing Then Best = Match
                If Releases.Count < 100 Then Return Best
                Page += 1
            Loop
        End Using
    End Function

    Friend Function FindUpdate(Releases As JArray, InstalledVersion As Version) As Release
        Dim Latest As JObject = Nothing
        Dim BestVersion = InstalledVersion
        For Each Candidate In Releases.OfType(Of JObject)()
            If Candidate.Value(Of Boolean)("draft") OrElse Candidate.Value(Of Boolean)("prerelease") Then Continue For
            Dim Tag = Candidate.Value(Of String)("tag_name")
            Dim Parsed As Version = Nothing
            If Tag Is Nothing OrElse Not Regex.IsMatch(Tag, "\Av(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z") OrElse
                Not Version.TryParse(Tag.Substring(1), Parsed) OrElse Parsed <= BestVersion Then Continue For
            Latest = Candidate
            BestVersion = Parsed
        Next
        If Latest Is Nothing Then Return Nothing

        Dim Assets = TryCast(Latest("assets"), JArray)
        Dim Asset = Assets?.OfType(Of JObject)().SingleOrDefault(Function(Item) Item.Value(Of String)("name") = AssetName)
        Dim Hash = Asset?.Value(Of String)("digest")
        Dim Size = If(Asset?.Value(Of Long)("size"), 0)
        Dim Url = $"https://github.com/{Repository}/releases/download/v{BestVersion}/{AssetName}"
        If Asset Is Nothing OrElse Asset.Value(Of String)("state") <> "uploaded" OrElse
            Not String.Equals(Asset.Value(Of String)("browser_download_url"), Url, StringComparison.Ordinal) OrElse
            Hash Is Nothing OrElse Not Regex.IsMatch(Hash, "\Asha256:[0-9a-fA-F]{64}\z") OrElse Size <= 0 OrElse Size > MaxAssetBytes Then
            Throw New InvalidDataException($"GitHub 发布 v{BestVersion} 缺少可校验的 {AssetName}。")
        End If
        Return New Release(BestVersion, New Uri(Url), Hash.Substring("sha256:".Length), Size)
    End Function

    Friend Sub CheckIdle()
        If HasRunningMinecraft OrElse McLaunchLoader.State = LoadState.Loading OrElse HasDownloadingTask() OrElse McLoginMsLoader.State = LoadState.Loading Then
            Throw New InvalidOperationException("请等游戏、登录和下载任务结束后再更新。")
        End If
    End Sub

    Friend Async Function DownloadAsync(Update As Release) As Task(Of String)
        Dim Target = StagedPath(PathExe, Guid.NewGuid())
        Try
            Using Timeout As New CancellationTokenSource(TimeSpan.FromMinutes(3)), Client = CreateClient()
                Dim Url = Update.DownloadUrl
                For Redirect As Integer = 0 To 3
                    Using Response = Await Client.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, Timeout.Token).ConfigureAwait(False)
                        If Response.StatusCode = HttpStatusCode.Found OrElse Response.StatusCode = HttpStatusCode.TemporaryRedirect OrElse CInt(Response.StatusCode) = 308 Then
                            Url = Response.Headers.Location
                            If Not IsAssetRedirect(Url) Then Throw New InvalidDataException("更新下载跳转到了未知地址。")
                            Continue For
                        End If
                        Response.EnsureSuccessStatusCode()
                        Using Source = Await Response.Content.ReadAsStreamAsync().ConfigureAwait(False),
                              Destination As New FileStream(Target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, True)
                            Dim Buffer(65535) As Byte
                            Dim Total As Long = 0
                            Do
                                Dim Read = Await Source.ReadAsync(Buffer, 0, Buffer.Length, Timeout.Token).ConfigureAwait(False)
                                If Read = 0 Then Exit Do
                                Total += Read
                                If Total > Update.Size Then Throw New InvalidDataException("更新文件超过发布时记录的大小。")
                                Await Destination.WriteAsync(Buffer, 0, Read, Timeout.Token).ConfigureAwait(False)
                            Loop
                        End Using
                        VerifyFile(Target, Update.Version, Update.Hash, Update.Size)
                        Return Target
                    End Using
                Next
                Throw New InvalidDataException("更新下载跳转次数过多。")
            End Using
        Catch
            TryDelete(Target)
            Throw
        End Try
    End Function

    Private Function CreateClient() As HttpClient
        Dim Client As New HttpClient(New HttpClientHandler With {.AllowAutoRedirect = False, .UseCookies = False})
        Client.Timeout = TimeSpan.FromSeconds(30)
        Client.MaxResponseContentBufferSize = 8 * 1024 * 1024
        Client.DefaultRequestHeaders.UserAgent.ParseAdd($"PCL-YYH/{VersionBaseName}")
        Return Client
    End Function

    Friend Function IsAssetRedirect(Url As Uri) As Boolean
        Return Url IsNot Nothing AndAlso Url.IsAbsoluteUri AndAlso Url.Scheme = Uri.UriSchemeHttps AndAlso
            Url.IsDefaultPort AndAlso Url.UserInfo = "" AndAlso
            (Url.IdnHost = "release-assets.githubusercontent.com" OrElse Url.IdnHost = "objects.githubusercontent.com")
    End Function

    Friend Sub VerifyFile(Location As String, ExpectedVersion As Version, ExpectedHash As String, ExpectedSize As Long)
        Using Stream = File.OpenRead(Location), Hasher = SHA256.Create()
            If Stream.Length <> ExpectedSize Then Throw New InvalidDataException("更新文件大小不符。")
            Dim ActualHash = BitConverter.ToString(Hasher.ComputeHash(Stream)).Replace("-", "")
            If Not String.Equals(ActualHash, ExpectedHash, StringComparison.OrdinalIgnoreCase) Then
                Throw New InvalidDataException("更新文件的 SHA-256 校验失败。")
            End If
        End Using
        Dim Info = FileVersionInfo.GetVersionInfo(Location)
        If (Info.ProductName <> LauncherName AndAlso Info.ProductName <> LegacyProductName) OrElse
            Info.ProductVersion <> ExpectedVersion.ToString() Then
            Throw New InvalidDataException("更新文件的产品或版本信息不符。")
        End If
    End Sub

    Friend Sub StartInstaller(Update As Release, Staged As String)
        Dim Ticket = Guid.ParseExact(Path.GetFileNameWithoutExtension(Staged).Substring(".pcl-update-".Length), "N")
        Dim Worker = WorkerPath(Ticket)
        Directory.CreateDirectory(Path.GetDirectoryName(Worker))
        Try
            File.Copy(PathExe, Worker)
            Using Ready As New EventWaitHandle(False, EventResetMode.AutoReset, ReadyName(Ticket)),
                  Current = Process.GetCurrentProcess()
                Dim Arguments = $"--apply-update {Current.Id} ""{PathExe}"" {Ticket:N} {Update.Version} {Update.Hash} {Update.Size}"
                Using Installer = Process.Start(New ProcessStartInfo(Worker, Arguments) With {
                    .WorkingDirectory = Path.GetDirectoryName(PathExe), .UseShellExecute = False, .CreateNoWindow = True, .WindowStyle = ProcessWindowStyle.Hidden
                })
                    If Installer Is Nothing OrElse Not Ready.WaitOne(5000) Then Throw New IOException("无法启动更新程序。")
                End Using
            End Using
        Catch
            TryDelete(Worker)
            RemoveWorkerFolder(Ticket)
            Throw
        End Try
    End Sub

    Friend Function ApplyFromCommandLine(Args As String()) As Integer
        Dim Ticket As Guid
        Dim ParentId As Integer
        Dim ExpectedVersion As Version = Nothing
        Dim ExpectedSize As Long
        If Args.Length <> 7 OrElse Not Integer.TryParse(Args(1), ParentId) OrElse
            Not Guid.TryParseExact(Args(3), "N", Ticket) OrElse Not Version.TryParse(Args(4), ExpectedVersion) OrElse
            ExpectedVersion <= CurrentVersion OrElse Not Regex.IsMatch(Args(5), "\A[0-9a-fA-F]{64}\z") OrElse
            Not Long.TryParse(Args(6), NumberStyles.None, CultureInfo.InvariantCulture, ExpectedSize) OrElse
            ExpectedSize <= 0 OrElse ExpectedSize > MaxAssetBytes Then Return 1

        Dim Target As String = Path.GetFullPath(Args(2))
        If Not String.Equals(GetType(Application).Assembly.Location, WorkerPath(Ticket), StringComparison.OrdinalIgnoreCase) OrElse
            Not Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) Then Return 1
        Dim Staged = StagedPath(Target, Ticket)
        Dim Backup = Staged & ".backup"
        Dim OldExited As Boolean = False
        Try
            Using Parent = Process.GetProcessById(ParentId), Ready = EventWaitHandle.OpenExisting(ReadyName(Ticket))
                If Not String.Equals(Parent.MainModule.FileName, Target, StringComparison.OrdinalIgnoreCase) Then Return 1
                Ready.Set()
                OldExited = Parent.WaitForExit(15000)
            End Using
            If Not OldExited Then Throw New IOException("启动器仍在运行，请关闭后重试。")
            VerifyFile(Staged, ExpectedVersion, Args(5), ExpectedSize)
            File.Replace(Staged, Target, Backup)
            LaunchAndWaitForWindow(Target, Ticket)
            TryDelete(Backup)
            Return 0
        Catch ex As Exception
            Dim Message = "更新失败。" & ex.Message
            If OldExited Then
                Try
                    If File.Exists(Backup) Then
                        If File.Exists(Target) Then
                            File.Replace(Backup, Target, Nothing)
                        Else
                            File.Move(Backup, Target)
                        End If
                    End If
                    Using Previous = StartLauncher(Target, Ticket)
                    End Using
                    Message &= vbCrLf & "已重新打开原版本。"
                Catch Recovery As Exception
                    Message &= vbCrLf & "未能自动恢复。" & Recovery.Message
                    If File.Exists(Backup) Then Message &= vbCrLf & "原版本备份：" & Backup
                End Try
            End If
            MessageBox.Show(Message, $"{LauncherName} 更新", MessageBoxButton.OK, MessageBoxImage.Warning)
            Return 1
        Finally
            TryDelete(Staged)
        End Try
    End Function

    Private Function StartLauncher(Target As String, Ticket As Guid) As Process
        Return Process.Start(New ProcessStartInfo(Target, $"--update-cleanup {Ticket:N}") With {
            .WorkingDirectory = Path.GetDirectoryName(Target), .UseShellExecute = False
        })
    End Function

    Private Sub LaunchAndWaitForWindow(Target As String, Ticket As Guid)
        Using Updated = StartLauncher(Target, Ticket)
            If Updated Is Nothing Then Throw New IOException("新版启动器未能打开。")
            Dim Timer = Stopwatch.StartNew()
            While Timer.Elapsed < TimeSpan.FromSeconds(30) AndAlso Not Updated.HasExited
                Updated.Refresh()
                If Updated.MainWindowHandle <> IntPtr.Zero AndAlso
                    (Updated.MainWindowTitle = LauncherName OrElse
                     Regex.IsMatch(Updated.MainWindowTitle, "\APlain Craft Launcher(?: 2)?\s*\z")) Then Return
                Thread.Sleep(150)
            End While
            If Not Updated.HasExited Then
                Updated.Kill()
                Updated.WaitForExit(5000)
            End If
            Throw New IOException("新版启动器未能显示主窗口。")
        End Using
    End Sub

    Friend Sub CleanupAfterUpdate(Args As String())
        Dim Ticket As Guid
        If Args.Length <> 2 OrElse Args(0) <> "--update-cleanup" OrElse Not Guid.TryParseExact(Args(1), "N", Ticket) Then Return
        RunInNewThread(
            Sub()
                Dim Worker = WorkerPath(Ticket)
                For Attempt As Integer = 1 To 40
                    TryDelete(Worker)
                    If Not File.Exists(Worker) Then Exit For
                    Thread.Sleep(1000)
                Next
                RemoveWorkerFolder(Ticket)
            End Sub, "Launcher Update Cleanup")
    End Sub

    Private Function ReadyName(Ticket As Guid) As String
        Return $"Local\PCL-YYH.Update.{Ticket:N}"
    End Function

    Private Function WorkerPath(Ticket As Guid) As String
        Return Path.Combine(WorkerCache, Ticket.ToString("N"), AssetName)
    End Function

    Private Function StagedPath(Target As String, Ticket As Guid) As String
        Return Path.Combine(Path.GetDirectoryName(Target), $".pcl-update-{Ticket:N}.tmp")
    End Function

    Private Sub RemoveWorkerFolder(Ticket As Guid)
        Try
            Directory.Delete(Path.GetDirectoryName(WorkerPath(Ticket)))
        Catch ex As IOException
        Catch ex As UnauthorizedAccessException
        End Try
    End Sub

    Friend Sub TryDelete(Location As String)
        If Location Is Nothing Then Return
        Try
            File.Delete(Location)
        Catch ex As IOException
        Catch ex As UnauthorizedAccessException
        End Try
    End Sub
End Module
