namespace N1XLaunch;

/// <summary>An app in the Start menu, with the program behind it when Windows knows that.</summary>
public record StartApp(string Name, string Id, string Target)
{
    /// <summary>What opens it.</summary>
    public string Parsing => @"shell:AppsFolder\" + Id;
}

/// <summary>Reads the Start menu.</summary>
static class StartMenu
{
    public static List<StartApp> Apps()
    {
        var list = new List<StartApp>();
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (dynamic item in shell.NameSpace("shell:AppsFolder").Items())
                list.Add(new((string)item.Name, (string)item.Path, item.ExtendedProperty("System.Link.TargetParsingPath") as string ?? ""));
        }
        catch (Exception) { } // keep the ones found so far
        return list;
    }
}
