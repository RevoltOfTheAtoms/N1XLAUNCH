using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace N1XLaunch;

/// <summary>Who made a tool's files and who can change them, because starting a tool runs them as this user.</summary>
public static class Trust
{
    /// <summary>The user who runs the launcher.</summary>
    public static readonly SecurityIdentifier Me = CurrentUser();
    static SecurityIdentifier CurrentUser() { using var id = WindowsIdentity.GetCurrent(); return id.User!; }

    /// <summary>Everyone else who has ever signed in to this PC.</summary>
    public static List<string> Others()
    {
        using var all = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        return (all?.GetSubKeyNames() ?? []).Where(sid =>
        {
            if (!IsPerson(sid) || sid == Me.Value) return false;
            using var k = all!.OpenSubKey(sid);
            return k?.GetValue("ProfileImagePath") is string folder && Directory.Exists(folder);
        }).ToList();
    }
    /// <summary>A local, domain or Microsoft Entra account, not one that belongs to Windows.</summary>
    static bool IsPerson(string sid) => sid.StartsWith("S-1-5-21-") || sid.StartsWith("S-1-12-1-");

    /// <summary>
    /// Why the user should think twice before a tool's start script, stop script or both run. It gives every reason, because
    /// a yes counts for all that was asked about. Null when there is none, or when Windows asks by itself.
    /// </summary>
    public static string? Doubt(Tool t, bool start, bool stop)
    {
        var files = new List<string>();
        if (start && !t.InStartMenu) files.Add(InFolder(t, t.Path));
        if (stop && t.StopScript != "") files.Add(InFolder(t, t.StopScript));
        files.RemoveAll(f => !Path.IsPathFullyQualified(f)); // it cannot be found, so there is nothing to look at
        bool windowsAsks = t.Kind == Kind.App && !LaunchScript.IsPowerShell(t.Path);

        var open = Others().Count == 0 ? [] : files.Where(OthersCanChange).Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var marked = files.Where(f => Downloaded(f) && !(windowsAsks && f == t.Path)).Select(Path.GetFileName).ToList();
        var reasons = new List<string>();
        if (open.Count > 0) reasons.Add($"Other users of this PC can change its files, which are in {string.Join(" and ", open)}. Moving it to your own user folder prevents that.");
        if (marked.Count > 0) reasons.Add($"Windows marked {string.Join(" and ", marked)} as downloaded from the internet, and would normally warn before running that.");
        return reasons.Count > 0 ? string.Join(" ", reasons) : null;
    }

    /// <summary>A tool added by hand in config.json can name a script without its folder.</summary>
    static string InFolder(Tool t, string script) => Path.Combine(t.WorkDir != "" ? t.WorkDir : Path.GetDirectoryName(t.Path) ?? "", script);

    public static bool Downloaded(string file)
    {
        try { return Regex.IsMatch(File.ReadAllText(file + ":Zone.Identifier"), @"(?m)^ZoneId=[34]"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Whether other users can change a file that the launcher runs, or add files next to it. Windows allows that by default
    /// for folders directly on C:\, whoever made them. False when the permissions cannot be read.
    /// </summary>
    public static bool OthersCanChange(string file)
    {
        const int write = 0x2 | 0x4 | 0x40 | 0x10000 | 0x40000 | 0x80000 | 0x10000000 | 0x40000000; // add, delete, change permissions or owner
        // Everyone, anyone signed in, the Users and Guests groups, or another person. 500 and 512 are administrators.
        static bool Other(string who) => who is "S-1-1-0" or "S-1-5-4" or "S-1-5-11" or "S-1-5-32-545" or "S-1-5-32-546"
            || IsPerson(who) && who != Me.Value && !who.EndsWith("-500") && !who.EndsWith("-512");
        static bool Open(FileSystemSecurity s) => s.GetOwner(typeof(SecurityIdentifier)) is { } owner && Other(owner.Value) // an owner can always get access
            || s.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any(r => r.AccessControlType == AccessControlType.Allow
                && (r.PropagationFlags & PropagationFlags.InheritOnly) == 0 && ((int)r.FileSystemRights & write) != 0 && Other(r.IdentityReference.Value));
        const AccessControlSections parts = AccessControlSections.Access | AccessControlSections.Owner;
        try
        {
            return Open(new FileInfo(file).GetAccessControl(parts)) || Open(new DirectoryInfo(Path.GetDirectoryName(file)!).GetAccessControl(parts));
        }
        catch (SystemException) { return false; } // such as a drive that has no permissions
    }

    static IEnumerable<string> ScriptFiles(string dir) =>
        // Scripts that link to another computer are left out of the search anyway, and must not be opened here.
        Directory.GetFiles(dir).Where(f => Regex.IsMatch(f, @"\.(bat|cmd|ps1)$", RegexOptions.IgnoreCase) && Files.LocalFile(dir, Path.GetFileName(f)));

    /// <summary>
    /// Whether someone else who uses this PC made a folder or a script in it. For folders outside C:\ and the user's own,
    /// such as Documents on a second drive, where files may well have come from another PC.
    /// </summary>
    public static bool Theirs(string dir, List<string> others)
    {
        bool Made(FileSystemSecurity s) => s.GetOwner(typeof(SecurityIdentifier)) is { } o && others.Contains(o.Value);
        try
        {
            return Made(new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Owner)) ||
                ScriptFiles(dir).Any(f => Made(new FileInfo(f).GetAccessControl(AccessControlSections.Owner)));
        }
        catch (SystemException) { return false; }
    }

    /// <summary>
    /// Whether a folder and the scripts in it belong to this user, Windows or an administrator. Every user of a PC can add
    /// folders to C:\ and files to most folders there, and Start would run their scripts as this user.
    /// </summary>
    public static bool Ours(string dir)
    {
        static bool Trusted(FileSystemSecurity s) => s.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier o &&
            (o == Me || o.IsWellKnown(WellKnownSidType.LocalSystemSid) || o.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
        try
        {
            return Trusted(new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Owner)) &&
                ScriptFiles(dir).All(f => Trusted(new FileInfo(f).GetAccessControl(AccessControlSections.Owner)));
        }
        catch (SystemException) { return false; }
    }
}
