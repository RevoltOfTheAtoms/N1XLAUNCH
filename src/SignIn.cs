using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;

namespace N1XLaunch;

/// <summary>
/// Opens the launcher at sign-in with a scheduled task. Windows starts the programs in the Run registry key
/// one after another, so there the launcher waited for Steam and others, up to half a minute.
/// </summary>
public static class SignIn
{
    /// <summary>One for each user of the PC: Windows does not let one user replace the task of another.</summary>
    static readonly string Name = App.Id + "-" + User();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string? title);

    static dynamic Folder()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        return service.GetFolder("\\");
    }

    static string User() { using var id = WindowsIdentity.GetCurrent(); return id.User!.Value; }

    static bool Has(string task)
    {
        try { return Folder().GetTask(task).Enabled; }
        catch { return false; } // there is no such task, or it belongs to someone else
    }

    public static bool Enabled => Has(Name);

    public static void Set(bool on)
    {
        if (on)
        {
            var user = User();
            // Priority 5 is normal; the default for tasks is lower and the tools would inherit it.
            Folder().RegisterTask(Name, $"""
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <RegistrationInfo><Description>Opens {App.Title} at sign-in.</Description></RegistrationInfo>
                  <Triggers><LogonTrigger><UserId>{user}</UserId></LogonTrigger></Triggers>
                  <Principals><Principal id="Me"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
                  <Settings>
                    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                    <Priority>5</Priority>
                  </Settings>
                  <Actions Context="Me"><Exec><Command>{SecurityElement.Escape(Environment.ProcessPath)}</Command><Arguments>--boot</Arguments></Exec></Actions>
                </Task>
                """, 6 /* create or update */, null, null, 3 /* interactive token */);
        }
        else if (Has(Name)) Folder().DeleteTask(Name, 0);
    }

    /// <summary>The task can run before the desktop exists; wait for the taskbar, at most 15 seconds.</summary>
    public static async Task Desktop()
    {
        for (int i = 0; i < 150 && FindWindow("Shell_TrayWnd", null) == 0; i++) await Task.Delay(100);
    }
}
