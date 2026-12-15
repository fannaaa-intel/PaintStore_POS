Imports System.Configuration
Imports System.Net
Imports System.Net.NetworkInformation
Imports MySql.Data.MySqlClient

Public Module Db
    ' One place that knows how to open a connection.
    Public Function GetConnection() As MySqlConnection
        Dim cs As String = ConfigurationManager.ConnectionStrings("PosDb").ConnectionString
        Return New MySqlConnection(cs)
    End Function

    Private _isServer As Boolean?

    ' True on the laptop that runs MySQL itself: the connection string names
    ' localhost, or one of this PC's own IP addresses (the server laptop is
    ' 192.168.137.1 on its own Mobile Hotspot). False on a client laptop.
    ' Worked out once; if it cannot be told, assume a client, whose wording
    ' ("is the server laptop on?") is the safer advice.
    Public ReadOnly Property IsServerLaptop As Boolean
        Get
            If Not _isServer.HasValue Then _isServer = DetectServer()
            Return _isServer.Value
        End Get
    End Property

    ' What to check when the database cannot be reached, worded for this laptop.
    Public ReadOnly Property UnreachableHint As String
        Get
            Return If(IsServerLaptop,
                      "check that XAMPP is open and MySQL is running",
                      "check that the server laptop is on, MySQL is running, and you are on the same Wi-Fi")
        End Get
    End Property

    Private Function DetectServer() As Boolean
        Try
            Dim host As String = New MySqlConnectionStringBuilder(
                ConfigurationManager.ConnectionStrings("PosDb").ConnectionString).Server.Trim()
            If host = "" OrElse host = "." OrElse
               host.Equals("localhost", StringComparison.OrdinalIgnoreCase) Then Return True

            Dim target As IPAddress = Nothing
            If Not IPAddress.TryParse(host, target) Then
                ' A computer name: is it this computer?
                Return host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)
            End If
            If IPAddress.IsLoopback(target) Then Return True

            For Each nic In NetworkInterface.GetAllNetworkInterfaces()
                For Each ua In nic.GetIPProperties().UnicastAddresses
                    If ua.Address.Equals(target) Then Return True
                Next
            Next
        Catch ex As Exception
            ErrorLog.Write("Db.DetectServer", ex)
        End Try
        Return False
    End Function
End Module
