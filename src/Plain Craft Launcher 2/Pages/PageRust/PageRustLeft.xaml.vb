Public Class PageRustLeft

    Private Sub PageRustLeft_Loaded(sender As Object, e As RoutedEventArgs) Handles Me.Loaded
        If Not IsPageSwitched Then ItemLaunch.SetChecked(True, False, False)
    End Sub
    Private IsPageSwitched As Boolean
    Private Sub PageRustLeft_Unloaded(sender As Object, e As RoutedEventArgs) Handles Me.Unloaded
        IsPageSwitched = False
    End Sub

#Region "Page switching"

    ''' <summary>
    ''' The selected Rust sub-page.
    ''' </summary>
    Public PageID As FormMain.PageSubType
    Public Sub New()
        InitializeComponent()
        PageID = FormMain.PageSubType.RustLaunch
        RustInit()
    End Sub

    Public Sub SelectPage(ID As FormMain.PageSubType, IsCurrent As Boolean)
        Dim Item = PanItem.Children.OfType(Of MyListItem).FirstOrDefault(Function(i) CInt(i.Tag) = CInt(ID))
        If Item Is Nothing OrElse Item.Visibility <> Visibility.Visible Then Throw New ArgumentOutOfRangeException(NameOf(ID))
        Item.SetChecked(True, True, IsCurrent)
    End Sub

    Private Sub PageCheck(sender As MyListItem, e As EventArgs) Handles ItemLaunch.Check, ItemInstance.Check, ItemDownload.Check, ItemSetup.Check
        If sender.Tag IsNot Nothing Then PageChange(Val(sender.Tag))
    End Sub

    ''' <summary>
    ''' Gets (creating if needed) the right-hand page for a sub-page.
    ''' </summary>
    Public Function PageGet(Optional ID As FormMain.PageSubType = -1) As MyPageRight
        If ID = -1 Then ID = PageID
        Select Case ID
            Case FormMain.PageSubType.RustLaunch
                If FrmRustLaunch Is Nothing Then FrmRustLaunch = New PageRustLaunch
                Return FrmRustLaunch
            Case FormMain.PageSubType.RustInstance
                If FrmRustInstance Is Nothing Then FrmRustInstance = New PageRustInstance
                Return FrmRustInstance
            Case FormMain.PageSubType.RustDownload
                If FrmRustDownload Is Nothing Then FrmRustDownload = New PageRustDownload
                Return FrmRustDownload
            Case FormMain.PageSubType.RustSetup
                If FrmRustSetup Is Nothing Then FrmRustSetup = New PageRustSetup
                Return FrmRustSetup
            Case Else
                Throw New Exception("未知的 Rust 子页面种类：" & ID)
        End Select
    End Function

    Public Sub PageChange(ID As FormMain.PageSubType)
        If PageID = ID Then Return
        AniControlEnabled += 1
        IsPageSwitched = True
        Try
            PageChangeRun(PageGet(ID))
            PageID = ID
        Catch ex As Exception
            Logger.Error(ex, $"切换 Rust 分页面失败（ID {ID}）")
        Finally
            AniControlEnabled -= 1
        End Try
    End Sub
    Private Shared Sub PageChangeRun(Target As MyPageRight)
        AniStop("FrmMain PageChangeRight")
        If Target.Parent IsNot Nothing Then Target.SetValue(ContentPresenter.ContentProperty, Nothing)
        FrmMain.PageRight = Target
        CType(FrmMain.PanMainRight.Child, MyPageRight).PageOnExit()
        AniStart({
            AaCode(
            Sub()
                CType(FrmMain.PanMainRight.Child, MyPageRight).PageOnForceExit()
                FrmMain.PanMainRight.Child = FrmMain.PageRight
                FrmMain.PageRight.Opacity = 0
            End Sub, 130),
            AaCode(
            Sub()
                FrmMain.PageRight.Opacity = 1
                FrmMain.PageRight.PageOnEnter()
            End Sub, 30, True)
        }, "PageLeft PageChange")
    End Sub

#End Region

End Class
