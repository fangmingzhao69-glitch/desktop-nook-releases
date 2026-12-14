using System.Diagnostics;
using System.IO;
using DesktopNook.Core;

namespace DesktopNook.App;

internal static class ItemLauncher
{
    public static void Launch(NookStore store,NookItem item)
    {
        if(item.Kind == "recycle-bin") Process.Start(new ProcessStartInfo("explorer.exe","shell:::" + WindowsRecycleBin.RecycleId){UseShellExecute=true});
        else
        {
            var path = store.ManagedPath(item);
            if(!File.Exists(path)&&!Directory.Exists(path)) throw new FileNotFoundException("托管项目不存在，请打开数据目录检查备份。",path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute=true, WorkingDirectory=Path.GetDirectoryName(item.OriginalPath)! });
        }
    }
}
