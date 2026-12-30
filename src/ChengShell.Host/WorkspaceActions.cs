using Microsoft.Win32;

namespace ChengShell.Host;

sealed partial class Shell
{
    bool WorkspaceEnabled()=>plugins.Any(p=>p.Widget?.Kind=="pins" && Enabled(p));
    void AddWorkspace(string[] paths)
    {
        if(check || !WorkspaceEnabled() || paths.Length==0) return;
        var next=Workspace.Add(config,paths.Take(128));
        int count=next.Workspace.Length-config.Workspace.Length;
        Change(next);
        if(count!=paths.Length)
            Hint(next.Workspace.Length==Workspace.Limit?$"工作区已满，最多 {Workspace.Limit} 项":
                $"已添加 {count} 项，跳过重复、不可用或不支持的文件");
    }

    void WorkspaceAction(JsonElement value)
    {
        var action=value.GetProperty("action").GetString();
        if(action is "folder" or "file")
        {
            if(dialog) return;
            dialog=true;
            try
            {
                if(action=="folder")
                {
                    var picker=new OpenFolderDialog {Multiselect=true,Title="添加工作目录"};
                    if(picker.ShowDialog()==true) AddWorkspace(picker.FolderNames);
                }
                else
                {
                    var picker=new OpenFileDialog {Multiselect=true,DereferenceLinks=false,Title="添加应用、快捷方式或文档",
                        Filter="应用与常用文件|"+Workspace.Files};
                    if(picker.ShowDialog()==true) AddWorkspace(picker.FileNames);
                }
            }
            finally {dialog=false;}
            return;
        }
        // A path from JavaScript is only a lookup key, never an executable.
        var key=value.GetProperty("path").GetString();
        var item=config.Workspace.FirstOrDefault(x=>x.Path==key);
        if(item==null) return;
        if(action is "remove" or "first")
        {
            Change(Workspace.Manage(config,item.Path,action=="remove"));
            return;
        }
        if(Workspace.Resolve(item.Path)!=item) {Hint("入口已失效，可右键移除");return;}
        if(action=="open")
            Process.Start(new ProcessStartInfo(item.Path){UseShellExecute=true})?.Dispose();
        else if(action=="locate")
        {
            var explorer=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
            Process.Start(new ProcessStartInfo(explorer){UseShellExecute=false,ArgumentList={"/select,",item.Path}})?.Dispose();
        }
    }
}
