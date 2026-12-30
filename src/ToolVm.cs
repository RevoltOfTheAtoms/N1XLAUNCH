using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Media;

namespace N1XLaunch;

public enum State { Offline, Starting, Online, Stopping, Failed }

public class ToolVm : INotifyPropertyChanged
{
    readonly Config _config;
    public Tool Tool { get; }
    public State State { get; private set; }
    public bool OnNetwork { get; private set; }
    public string PortTakenBy { get; private set; } = "";
    public bool LanWanted { get; private set; }
    public ImageSource? Icon { get; }
    public bool OpenWhenReady { get; set; }
    Process? _watch;
    DateTime _since;

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Raised when a tool the user started is ready.</summary>
    public event Action<ToolVm>? Ready;

    public ToolVm(Tool tool, Config config)
    {
        Tool = tool; _config = config;
        tool.DefaultPort = tool.Port;
        if (config.Tools.TryGetValue(tool.Id, out var o))
        {
            tool.Name = o.Name ?? tool.Name; tool.Args = o.Args ?? tool.Args; tool.Port = o.Port ?? tool.Port;
        }
        Icon = Native.Icon(tool.Icon);
        RefreshLan();
    }

    public Override Prefs => _config.For(Tool.Id);
    public bool Hidden => _config.Tools.TryGetValue(Tool.Id, out var o) && o.Hidden;
    public bool Pinned => _config.Tools.TryGetValue(Tool.Id, out var o) && o.Pinned;

    public bool TrustFolder => _config.Tools.TryGetValue(Tool.Id, out var o) && o.TrustFolder;

    public void RefreshLan()
    {
        var saved = _config.Tools.TryGetValue(Tool.Id, out var o) ? o.Lan : null;
        LanWanted = Runner.StoresLan(Tool) ? Runner.ReadLan(Tool) ?? false : saved ?? Runner.ReadLan(Tool) ?? false;
    }

    public void SetLan(bool lan)
    {
        if (Runner.StoresLan(Tool)) Runner.WriteLan(Tool, lan); else Prefs.Lan = lan;
        LanWanted = lan;
        Changed();
    }

    /// <summary>Stores the port for the next start.</summary>
    public void SetPort(int port)
    {
        if (Tool.Ports == PortMode.VllmYaml) Runner.WritePort(port);
        else if (Tool.Custom) _config.Custom.First(t => t.Id == Tool.Id).Port = port;
        else Prefs.Port = port == Tool.DefaultPort ? null : port;
        Tool.Port = port;
        Changed();
    }

    public void Begin(Process? watch) { _watch?.Dispose(); _watch = watch; _since = DateTime.UtcNow; Set(State.Starting); }
    /// <summary>Ends a start that has not opened its port yet.</summary>
    public void KillStart()
    {
        try { _watch?.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException) { }
    }
    public void Set(State s) { State = s; Changed(); }

    public void Apply(Status s)
    {
        // The first time a tool is seen sharing, and nothing has been saved, take that as the setting.
        if (s.OnNetwork && Tool.Lan == LanMode.Args && Prefs.Lan == null && !LanWanted) { Prefs.Lan = LanWanted = true; }
        var before = (State, OnNetwork, PortTakenBy);
        OnNetwork = s.OnNetwork; PortTakenBy = s.PortTakenBy;
        bool finished = false;
        if (State == State.Stopping) { }
        else if (s.Online) { finished = State == State.Starting; State = State.Online; }
        else if (State == State.Starting)
        {
            // A model can take minutes to load, so only give up when the process ends or a windowed app never appears.
            if (_watch is { HasExited: true } || (_watch == null && DateTime.UtcNow - _since > TimeSpan.FromSeconds(60)))
                State = _watch != null ? State.Failed : State.Offline;
        }
        else if (State != State.Failed) State = State.Offline;
        if (before != (State, OnNetwork, PortTakenBy)) Changed();
        if (finished) Ready?.Invoke(this);
    }

    public void Refresh() => Changed();
    void Changed() => PropertyChanged?.Invoke(this, new(null));

    // ---- What the card shows ----

    public string Name => Tool.Name;
    public string Description => Tool.Description;
    public string Initials => string.Concat(Tool.Name.Split(' ', '-').Where(w => w != "").Take(2).Select(w => char.ToUpper(w[0])));
    public bool NoIcon => Icon == null;
    public bool HasStatus => Tool.Kind != Kind.Terminal;
    public string StatusText => State switch
    {
        State.Online => Tool.Port > 0 && Tool.Kind == Kind.Server ? $"Online, port {Tool.Port}{Pending}" : "Running",
        State.Starting => "Starting",
        State.Stopping => "Stopping",
        State.Failed => "Stopped with an error",
        _ when Tool.Kind != Kind.Server || Tool.Port == 0 => "Offline",
        _ => $"Offline, port {Tool.Port}{(PortTakenBy != "" ? " in use" : "")}",
    };
    /// <summary>The switch was changed but the running tool still uses the old setting.</summary>
    string Pending => !CanLan || OnNetwork == LanWanted ? "" : OnNetwork ? ", on LAN until restart" : ", on LAN after restart";
    public Brush StatusBrush => (Brush)App.Current.Resources[State switch
    {
        State.Online => "On", State.Starting or State.Stopping => "Wait", State.Failed => "Bad", _ => "Dim",
    }];
    public bool Running => State == State.Online;
    public bool CanLan => Tool.Lan != LanMode.None;
    public bool NoLan => !CanLan;
    public string LanNote => Tool.LanNote;
    public bool LanEnabled => State is not (State.Starting or State.Stopping);
    public string LanText => LanWanted ? "On LAN" : "Local only";
    public string MainAction => State switch
    {
        State.Online => Tool.ApiOnly ? "Copy API" : HasPage && !Tool.OpensManager ? "Open" : "Show",
        State.Starting => "Starting",
        State.Stopping => "Stopping",
        _ => Tool.Kind == Kind.Server && !Tool.OpensManager ? "Start" : "Open",
    };
    public bool MainEnabled => State is not (State.Starting or State.Stopping);
    public bool CanStop => HasStatus && State is State.Online or State.Starting;
    public bool HasPage => Tool.Kind == Kind.Server && Tool.OpenUrl != "" && !Tool.ApiOnly;
    public string ApiUrl => $"http://{(OnNetwork && Runner.LanAddress() is { Length: > 0 } ip ? ip : "127.0.0.1")}:{Tool.Port}/v1";
}
