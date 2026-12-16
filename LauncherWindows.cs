using System;
using System.IO;
using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Nexus.Aurora;

internal static class LauncherWindows
{
    delegate bool Visit(IntPtr hwnd,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit callback,IntPtr data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd,uint command);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd,StringBuilder title,int length);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr hwnd,int command);

    internal static bool Matches(string store,string process,string title)=>store switch {
        "Steam"=> (process.Equals("steamwebhelper",StringComparison.OrdinalIgnoreCase)||process.Equals("steam",StringComparison.OrdinalIgnoreCase))&&title=="Steam",
        "Epic"=> process.Equals("EpicGamesLauncher",StringComparison.OrdinalIgnoreCase)&&title=="Epic Games Launcher",
        _=>false
    };
    static bool Running(PlayItem game){
        if(game.Store=="Steam")return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\Apps\"+game.Id,"Running",0) is int r&&r==1;
        if(game.Store!="Epic"||string.IsNullOrEmpty(game.Executable))return false;
        string path=Path.GetFullPath(game.Executable);
        bool found=false;
        foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path))){
            using(p)try{found|=string.Equals(p.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase);}
            catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){}
        }
        return found;
    }
    static bool Minimize(string store){
        bool sent=false;
        EnumWindows((hwnd,_)=>{
            if(!IsWindowVisible(hwnd)||!IsWindowEnabled(hwnd)||IsIconic(hwnd)||GetWindow(hwnd,4)!=IntPtr.Zero)return true;
            var caption=new StringBuilder(128);
            GetWindowText(hwnd,caption,caption.Capacity);
            if(caption.ToString() is not ("Steam" or "Epic Games Launcher"))return true;
            GetWindowThreadProcessId(hwnd,out uint id);
            try{
                using var process=Process.GetProcessById((int)id);
                if(Matches(store,process.ProcessName,caption.ToString()))
                    sent=ShowWindowAsync(hwnd,7); // SW_SHOWMINNOACTIVE preserves game focus.
            }catch(Exception e)when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){}
            return !sent;
        },IntPtr.Zero);
        return sent;
    }
    internal static async Task AfterLaunch(PlayItem game,CancellationToken cancel){
        if(game.Store is not ("Steam" or "Epic"))return;
        try{
            int checks=0;
            for(int i=0;i<60;i++){
                await Task.Delay(750,cancel).ConfigureAwait(false);
                if(!Running(game)){if(checks>0)return;continue;}
                cancel.ThrowIfCancellationRequested();
                if(Minimize(game.Store)||++checks>=4)return;
            }
        }catch(Exception e)when(e is OperationCanceledException or UnauthorizedAccessException or IOException or ArgumentException or System.Security.SecurityException or System.ComponentModel.Win32Exception){}
    }
    public static void Verify(string report){
        if(!Matches("Steam","steamwebhelper","Steam")||!Matches("Epic","EpicGamesLauncher","Epic Games Launcher")||
           Matches("Steam","steam","Sign in to Steam")||Matches("Steam","steam","Steam - Update")||
           Matches("Steam","EpicGamesLauncher","Epic Games Launcher")||Matches("Steam","Other","Steam")||Matches("Local","Steam","Steam"))
            throw new InvalidDataException("Unexpected launcher match");
        File.AppendAllText(report,"PASS Steam and Epic window selection, excluding other stores and prompt titles\n");
    }
}
