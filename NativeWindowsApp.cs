using System.Collections.Concurrent;
using System.ComponentModel;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace ControlledVideoApp;

public sealed class NativeWindowsApp(
    AppPaths paths,
    SourceCatalog sources,
    AuditLog audit,
    RequestQueue requests,
    DirectVideoDownloader downloader)
{
    private const string WindowClassName = "ControlledVideoAppWindow";
    private const uint WmCreate = 0x0001;
    private const uint WmDestroy = 0x0002;
    private const uint WmCommand = 0x0111;
    private const uint WmAppMessage = 0x8001;
    private const uint WsOverlappedWindow = 0x00CF0000;
    private const uint WsChild = 0x40000000;
    private const uint WsVisible = 0x10000000;
    private const uint WsBorder = 0x00800000;
    private const uint WsTabStop = 0x00010000;
    private const uint EsAutoHScroll = 0x0080;
    private const uint LbsNotify = 0x0001;
    private const uint LbsNoIntegralHeight = 0x0100;
    private const uint BnClicked = 0;
    private const uint LbAddString = 0x0180;
    private const uint LbResetContent = 0x0184;
    private const uint LbGetCurSel = 0x0188;

    private const int UrlInputId = 1001;
    private const int SubmitButtonId = 1002;
    private const int HostInputId = 1003;
    private const int AddSourceButtonId = 1004;
    private const int SourceListId = 1005;
    private const int RemoveSourceButtonId = 1006;
    private const int RequestListId = 1007;
    private const int ApproveButtonId = 1008;
    private const int DenyButtonId = 1009;
    private const int DownloadButtonId = 1010;

    private static readonly WindowProcedureDelegate WindowProcedureCallback = WindowProcedure;
    private static NativeWindowsApp? _active;

    private readonly ConcurrentQueue<string> _uiMessages = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly List<Guid> _visibleRequestIds = [];
    private readonly List<string> _visibleHosts = [];
    private nint _window;
    private nint _urlInput;
    private nint _hostInput;
    private nint _sourceList;
    private nint _requestList;
    private nint _statusLabel;

    public void Run()
    {
        _active = this;
        var instance = GetModuleHandleW(null);
        var windowClass = new WindowClass
        {
            Size = (uint)Marshal.SizeOf<WindowClass>(),
            WindowProcedure = Marshal.GetFunctionPointerForDelegate(WindowProcedureCallback),
            Instance = instance,
            Cursor = LoadCursorW(0, (nint)32512),
            BackgroundBrush = (nint)6,
            ClassName = WindowClassName
        };

        if (RegisterClassExW(ref windowClass) == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Impossible d’enregistrer la fenêtre principale.");
        }

        _window = CreateWindowExW(
            0,
            WindowClassName,
            "Téléchargements vidéo contrôlés",
            WsOverlappedWindow | WsVisible,
            100,
            80,
            1020,
            730,
            0,
            0,
            instance,
            0);

        if (_window == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Impossible de créer la fenêtre principale.");
        }

        ShowWindow(_window, 5);
        UpdateWindow(_window);

        while (true)
        {
            var result = GetMessageW(out var message, 0, 0, 0);
            if (result == 0)
            {
                break;
            }

            if (result == -1)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "La boucle d’événements Windows a échoué.");
            }

            TranslateMessage(ref message);
            DispatchMessageW(ref message);
        }

        _shutdown.Cancel();
        _shutdown.Dispose();
        _active = null;
    }

    private nint HandleMessage(nint window, uint message, nuint wParam, nint lParam)
    {
        try
        {
            if (message == WmCreate)
            {
                CreateControls(window);
                RefreshLists();
                SetStatus("Aucune URL n’est approuvée automatiquement. Vérifie chaque demande avant de décider.");
                return 0;
            }

            if (message == WmCommand && ((wParam >> 16) & 0xFFFF) == BnClicked)
            {
                HandleButton((int)(wParam & 0xFFFF));
                return 0;
            }

            if (message == WmAppMessage)
            {
                while (_uiMessages.TryDequeue(out var text))
                {
                    SetStatus(text);
                }

                RefreshLists();
                return 0;
            }

            if (message == WmDestroy)
            {
                _shutdown.Cancel();
                PostQuitMessage(0);
                return 0;
            }
        }
        catch (Exception exception) when (exception is ArgumentException
                                          or InvalidOperationException
                                          or IOException
                                          or UnauthorizedAccessException
                                          or Win32Exception)
        {
            if (message == WmCreate)
            {
                return -1;
            }

            SetStatus(exception.Message);
        }

        return DefWindowProcW(window, message, wParam, lParam);
    }

    private void CreateControls(nint window)
    {
        CreateControl(window, "STATIC", "Ajoute une URL directe. Analyse locale uniquement; approbation manuelle obligatoire.", 10, 10, 970, 24);
        _urlInput = CreateControl(window, "EDIT", "", 10, 40, 820, 28, WsBorder | EsAutoHScroll | WsTabStop, UrlInputId);
        CreateButton(window, "Examiner le lien", 840, 39, 140, 30, SubmitButtonId);

        CreateControl(window, "STATIC", "Sources approuvées — noms d’hôte exacts, sans joker", 10, 83, 450, 22);
        _hostInput = CreateControl(window, "EDIT", "", 10, 110, 320, 28, WsBorder | EsAutoHScroll | WsTabStop, HostInputId);
        CreateButton(window, "Ajouter", 340, 109, 110, 30, AddSourceButtonId);
        _sourceList = CreateControl(window, "LISTBOX", "", 10, 148, 440, 165, WsBorder | WsTabStop | LbsNotify | LbsNoIntegralHeight | 0x00200000, SourceListId);
        CreateButton(window, "Retirer la source sélectionnée", 10, 320, 260, 30, RemoveSourceButtonId);

        CreateControl(window, "STATIC", "Demandes vidéo", 480, 83, 500, 22);
        _requestList = CreateControl(window, "LISTBOX", "", 480, 110, 500, 365, WsBorder | WsTabStop | LbsNotify | LbsNoIntegralHeight | 0x00200000, RequestListId);
        CreateButton(window, "Approuver", 480, 485, 120, 32, ApproveButtonId);
        CreateButton(window, "Refuser", 610, 485, 100, 32, DenyButtonId);
        CreateButton(window, "Télécharger", 720, 485, 130, 32, DownloadButtonId);

        CreateControl(
            window,
            "STATIC",
            "RAPPEL DE SÉCURITÉ\r\nL’approbation ne prouve ni légalité ni sûreté. N’approuve que les contenus que tu es autorisé à télécharger.\r\nAucun contournement d’authentification, de restriction ou de redirection n’est effectué.\r\nLes liens onion v3 exigent un proxy HTTP système relié à Tor.",
            10,
            370,
            440,
            145,
            0x00000000);
        _statusLabel = CreateControl(window, "STATIC", "", 10, 540, 970, 70, 0x00000000);
        CreateControl(window, "STATIC", $"Dossier des fichiers : {paths.DownloadDirectory}", 10, 615, 970, 40, 0x00000000);
    }

    private void HandleButton(int id)
    {
        switch (id)
        {
            case SubmitButtonId:
                SubmitUrl();
                break;
            case AddSourceButtonId:
                AddSource();
                break;
            case RemoveSourceButtonId:
                RemoveSource();
                break;
            case ApproveButtonId:
                Decide(approve: true);
                break;
            case DenyButtonId:
                Decide(approve: false);
                break;
            case DownloadButtonId:
                StartDownload();
                break;
        }
    }

    private void SubmitUrl()
    {
        var request = requests.Submit(ReadText(_urlInput));
        audit.Write("link-submitted", request.Host, request.Id);
        SetWindowTextW(_urlInput, "");
        RefreshLists();
        SetStatus("URL vérifiée localement et placée en attente. Aucun réseau n’est contacté avant approbation et clic sur Télécharger.");
    }

    private void AddSource()
    {
        var host = UrlPolicy.NormalizeSourceHost(ReadText(_hostInput));
        sources.Add(host);
        audit.Write("source-added", host, null);
        SetWindowTextW(_hostInput, "");
        RefreshLists();
        SetStatus($"Source ajoutée : {host}. Son ajout ne certifie pas la légalité du contenu.");
    }

    private void RemoveSource()
    {
        var selection = (int)SendMessageW(_sourceList, LbGetCurSel, 0, 0);
        if (selection < 0 || selection >= _visibleHosts.Count)
        {
            throw new InvalidOperationException("Sélectionne d’abord une source.");
        }

        var host = _visibleHosts[selection];
        sources.Remove(host);
        audit.Write("source-removed", host, null);
        RefreshLists();
        SetStatus($"Source retirée : {host}. Les demandes déjà approuvées ne pourront plus être téléchargées.");
    }

    private void Decide(bool approve)
    {
        var request = GetSelectedRequest();
        var decision = approve
            ? requests.Approve(request.Id, sources)
            : requests.Deny(request.Id);
        audit.Write(approve ? "link-approved" : "link-denied", decision.Host, decision.Id);
        RefreshLists();
        SetStatus(approve ? "Lien approuvé. Le téléchargement reste une action séparée." : "Lien refusé.");
    }

    private void StartDownload()
    {
        var request = requests.BeginDownload(GetSelectedRequest().Id, sources);
        var cancellationToken = _shutdown.Token;
        RefreshLists();
        SetStatus("Téléchargement en cours. Seul un fichier vidéo direct autorisé est accepté.");
        _ = Task.Run(() => DownloadAsync(request, cancellationToken));
    }

    private async Task DownloadAsync(DownloadRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var fileName = await downloader.DownloadAsync(request, cancellationToken);
            var completed = requests.CompleteDownload(request.Id, fileName);
            audit.Write("video-downloaded", completed.Host, completed.Id);
            _uiMessages.Enqueue($"Téléchargement terminé : {fileName}");
        }
        catch (Exception exception) when (exception is HttpRequestException
                                          or IOException
                                          or InvalidOperationException
                                          or OperationCanceledException
                                          or SocketException
                                          or UnauthorizedAccessException)
        {
            requests.FailDownload(request.Id);
            var message = exception switch
            {
                OperationCanceledException => "Téléchargement annulé.",
                UnauthorizedAccessException => "Accès au dossier de téléchargement refusé.",
                IOException => "L’écriture du fichier ou du journal a échoué.",
                InvalidOperationException => exception.Message,
                _ => "La source ne fournit pas un fichier vidéo direct exploitable."
            };
            _uiMessages.Enqueue(message);
        }

        if (_window != 0)
        {
            PostMessageW(_window, WmAppMessage, 0, 0);
        }
    }

    private DownloadRequest GetSelectedRequest()
    {
        var selection = (int)SendMessageW(_requestList, LbGetCurSel, 0, 0);
        if (selection < 0 || selection >= _visibleRequestIds.Count)
        {
            throw new InvalidOperationException("Sélectionne d’abord une demande.");
        }

        var selectedId = _visibleRequestIds[selection];
        return requests.Get(selectedId);
    }

    private void RefreshLists()
    {
        SendMessageW(_sourceList, LbResetContent, 0, 0);
        _visibleHosts.Clear();
        foreach (var host in sources.GetHosts())
        {
            _visibleHosts.Add(host);
            SendMessageString(_sourceList, LbAddString, 0, host);
        }

        SendMessageW(_requestList, LbResetContent, 0, 0);
        _visibleRequestIds.Clear();
        foreach (var request in requests.GetAll())
        {
            _visibleRequestIds.Add(request.Id);
            var kind = request.IsOnion ? "onion" : "public";
            var line = $"{StatusLabel(request.Status)} | {kind} | {request.Host} | {request.Url}";
            SendMessageString(_requestList, LbAddString, 0, line);
        }
    }

    private static string StatusLabel(RequestStatus status) => status switch
    {
        RequestStatus.Pending => "À EXAMINER",
        RequestStatus.Approved => "APPROUVÉ",
        RequestStatus.Denied => "REFUSÉ",
        RequestStatus.Downloading => "EN COURS",
        RequestStatus.Downloaded => "TÉLÉCHARGÉ",
        _ => status.ToString()
    };

    private void SetStatus(string text)
    {
        if (_statusLabel != 0)
        {
            SetWindowTextW(_statusLabel, text);
        }
    }

    private nint CreateButton(nint parent, string text, int x, int y, int width, int height, int id) =>
        CreateControl(parent, "BUTTON", text, x, y, width, height, WsTabStop, id);

    private static nint CreateControl(
        nint parent,
        string className,
        string text,
        int x,
        int y,
        int width,
        int height,
        uint extraStyle = 0,
        int id = 0)
    {
        var control = CreateWindowExW(
            0,
            className,
            text,
            WsChild | WsVisible | extraStyle,
            x,
            y,
            width,
            height,
            parent,
            (nint)id,
            GetModuleHandleW(null),
            0);

        if (control == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Impossible de créer le contrôle {className}.");
        }

        return control;
    }

    private static string ReadText(nint control)
    {
        var length = GetWindowTextLengthW(control);
        var text = new StringBuilder(length + 1);
        GetWindowTextW(control, text, text.Capacity);
        return text.ToString().Trim();
    }

    private static nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam) =>
        _active?.HandleMessage(window, message, wParam, lParam)
        ?? DefWindowProcW(window, message, wParam, lParam);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WindowProcedureDelegate(nint window, uint message, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Size;
        public uint Style;
        public nint WindowProcedure;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint BackgroundBrush;
        [MarshalAs(UnmanagedType.LPWStr)] public string? MenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string ClassName;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public Point Point;
        public uint Private;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint GetModuleHandleW(string? moduleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WindowClass windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(
        uint extendedStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        nint parent,
        nint menu,
        nint instance,
        nint parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint DefWindowProcW(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(ref Message message);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Message message);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Message message, nint window, uint minimum, uint maximum);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadCursorW(nint instance, nint cursorName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    private static extern bool UpdateWindow(nint window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetWindowTextW(nint window, string text);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowTextW(nint window, StringBuilder text, int maximumCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(nint window);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessageW(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageString(nint window, uint message, nuint wParam, string lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);
}
