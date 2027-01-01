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
    /// <summary>When the state last changed, on the clock of Environment.TickCount64.</summary>
    long _since;
    /// <summary>What the search found, before the user's changes.</summary>
    readonly string _foundName, _foundArgs;
    /// <summary>It was started as Local only, but other computers can reach it anyway.</summary>
    public bool Exposed { get; private set; }
    /// <summary>A click on the card is still being handled.</summary>
    public bool Busy { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Raised when a tool the user started is ready.</summary>
    public event Action<ToolVm>? Ready;

    public ToolVm(Tool tool, Config config)
    {
        Tool = tool; _config = config;
        tool.DefaultPort = tool.Port;
        (_foundName, _foundArgs) = (tool.Name, tool.Args);
        if (Saved is { } o)
        {
            if (tool.Found != "" && !tool.Found.Equals(o.Found, StringComparison.OrdinalIgnoreCase))
            {
                // These settings are from before places were noted, or the tool they were made for is gone.
                o.Found = tool.Found; o.Trusted = o.StopTrusted = o.SaveLog = false;
                config.Unsaved = true;
            }
            tool.Name = o.Name ?? tool.Name; tool.Args = o.Args ?? tool.Args; tool.Port = o.Port ?? tool.Port;
        }
        Icon = Native.Icon(tool.Icon);
        RefreshLan();
    }

    Override? Saved => _config.Tools.GetValueOrDefault(Tool.Id);
    /// <summary>The user's settings for this tool, to change them.</summary>
    public Override Prefs
    {
        get
        {
            var o = _config.For(Tool.Id);
            if (Tool.Found != "") o.Found = Tool.Found;
            return o;
        }
    }
    public bool Hidden => Saved is { Hidden: true };
    public bool Pinned => Saved is { Pinned: true };
    public bool Trusted => Saved is { Trusted: true };
    public bool StopTrusted => Saved is { StopTrusted: true };
    public bool SavesLog => Saved is { SaveLog: true };

    public void RefreshLan() => LanWanted = (ToolSettings.StoresLan(Tool) ? null : Saved?.Lan) ?? ToolSettings.ReadLan(Tool) ?? false;

    public void SetLan(bool lan)
    {
        if (ToolSettings.StoresLan(Tool)) ToolSettings.WriteLan(Tool, lan); else Prefs.Lan = lan;
        LanWanted = lan;
        Changed();
    }

    /// <summary>
    /// Takes over what the user typed. Only what differs is stored, so that later changes to the tool are still detected.
    /// An empty name changes nothing, and neither do start options that were not shown (null).
    /// </summary>
    public void Edit(string name, string? args)
    {
        if (name.Trim() is { Length: > 0 } n && n != Tool.Name) SetName(n);
        if (args != null && args.Trim() != Tool.Args) SetArgs(args.Trim());
    }

    /// <summary>Goes back to the name and start options that the search found.</summary>
    public void UseDetected()
    {
        SetName(null);
        SetArgs(null);
    }

    /// <summary>Stores the name. Null means the detected one.</summary>
    void SetName(string? name)
    {
        Prefs.Name = name;
        Tool.Name = name ?? _foundName;
        Changed();
    }

    /// <summary>Stores the start options for the next start. Null means the detected ones.</summary>
    void SetArgs(string? args)
    {
        Prefs.Args = args;
        Tool.Args = args ?? _foundArgs;
        Changed();
    }

    /// <summary>Stores the port for the next start.</summary>
    public void SetPort(int port)
    {
        if (Tool.Ports == PortMode.VllmYaml) ToolSettings.WritePort(port);
        else if (Tool.Custom) _config.Custom.First(t => t.Id == Tool.Id).Port = port;
        else Prefs.Port = port == Tool.DefaultPort ? null : port;
        Tool.Port = port;
        Changed();
    }

    public void Begin(Process? watch) { _watch?.Dispose(); _watch = watch; Exposed = false; Set(State.Starting); }
    /// <summary>Ends a start that has not opened its port yet.</summary>
    public void KillStart()
    {
        if (_watch is { HasExited: false }) Runner.End(_watch.Id);
    }
    public void Set(State s) { State = s; _since = Environment.TickCount64; Changed(); }

    /// <summary>Takes over what was measured, unless that was before the last change here: then it says nothing about now.</summary>
    public void Apply(Status s, long measured)
    {
        if (measured < _since) return;
        // The first time a tool is seen sharing, and nothing has been saved, take that as the setting.
        if (State == State.Offline && s.OnNetwork && Tool.Lan == LanMode.Args && Saved?.Lan == null && !LanWanted) Prefs.Lan = LanWanted = true;
        var before = (State, OnNetwork, PortTakenBy);
        OnNetwork = s.OnNetwork; PortTakenBy = s.PortTakenBy;
        bool finished = false;
        if (State == State.Stopping) { }
        else if (s.Online)
        {
            finished = State == State.Starting;
            if (finished) Exposed = CanLan && s.OnNetwork && !LanWanted;
            State = State.Online;
        }
        else if (State == State.Starting)
        {
            // A model can take minutes to load, so only give up when the process ends or a windowed app never appears.
            if (_watch is { HasExited: true } || (_watch == null && Environment.TickCount64 - _since > 60_000))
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
    /// <summary>What the card starts. Names can come from a README, so the file itself must be easy to see.</summary>
    public string? Source => Tool.InStartMenu ? null : Tool.Path;
    public string Initials => string.Concat(Tool.Name.Split(' ', '-', '(').Where(w => w != "" && char.IsLetterOrDigit(w[0])).Take(2).Select(w => char.ToUpper(w[0])));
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
    /// <summary>The switch was changed but the running tool still uses the old setting, or the tool did not follow it.</summary>
    string Pending => !CanLan || OnNetwork == LanWanted ? "" : !OnNetwork ? ", on LAN after restart" : Exposed ? ", open to your LAN" : ", on LAN until restart";
    public Brush StatusBrush => (Brush)App.Current.Resources[State switch
    {
        State.Online => "On", State.Starting or State.Stopping => "Wait", State.Failed => "Bad", _ => "Dim",
    }];
    public bool Running => State == State.Online;
    public bool CanLan => Tool.Lan != LanMode.None;
    public bool NoLan => !CanLan;
    public string LanNote => Running && OnNetwork ? "Open to your LAN" : Tool.LanNote;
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
    public string ApiUrl => $"http://{(OnNetwork && Native.LanAddress() is { Length: > 0 } ip ? ip : "127.0.0.1")}:{Tool.Port}/v1";
}
