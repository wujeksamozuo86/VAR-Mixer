// Compiled separately with the .NET Framework compiler included with Windows 11.
using System;
using System.IO;
using System.IO.Compression;
using System.Windows.Forms;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Linq;
using System.Drawing;
using System.Reflection;
[assembly:AssemblyProduct("VAR Mixer")]
static class Launcher {
 // Microsoft release metadata: dotnetcli.blob.core.windows.net/dotnet/release-metadata/8.0/releases.json
 const string Patch="8.0.34";
 const string Core="d86d165a29dcdb71df23dd150a3fc5db6386fa55da5cb18c0c22889a0dab5071a3a2d852572e6cebfecf12b489870ac76243ae35665a746ed5b1011e7c68979d";
 const string Desktop="e2d06ff86f9bac6a72e0c624364f400f53d0361220d926db59baeffddc8e9483c4f80cf8eaebd5dc836e07a1d72293c7a75ec2adbf90c33957efe7771f5c2558";
 static readonly string Root=AppDomain.CurrentDomain.BaseDirectory;
 static readonly string Local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VARMixer","Tools","dotnet",Patch);
 static bool HasRuntime(string root){
  if(String.IsNullOrEmpty(root)||!File.Exists(Path.Combine(root,"dotnet.exe")))return false;
  try{
   string shared=Path.Combine(root,"shared");
   foreach(string path in Directory.GetDirectories(Path.Combine(shared,"Microsoft.WindowsDesktop.App"),"8.0.*")){
    string v=Path.GetFileName(path);Version ver;
    if(Version.TryParse(v,out ver)&&File.Exists(Path.Combine(path,"PresentationFramework.dll"))&&
      File.Exists(Path.Combine(shared,"Microsoft.NETCore.App",v,"coreclr.dll"))&&
      File.Exists(Path.Combine(root,"host","fxr",v,"hostfxr.dll")))return true;
   }
  }catch(IOException){}catch(UnauthorizedAccessException){}
  return false;
 }
 static string Find(){
  foreach(string path in new[]{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"dotnet"),
    Environment.GetEnvironmentVariable("DOTNET_ROOT_X64"),Environment.GetEnvironmentVariable("DOTNET_ROOT"),Local})
   if(HasRuntime(path))return path;
  return null;
 }
 static async Task Fetch(HttpClient client,string stage,bool desktop,Action<string> progress,CancellationToken cancel){
  string label=desktop?"2/2  Windows Desktop":"1/2  .NET Runtime";
  string url="https://builds.dotnet.microsoft.com/dotnet/"+(desktop?"WindowsDesktop/":"Runtime/")+Patch+"/"+(desktop?"windowsdesktop":"dotnet")+"-runtime-"+Patch+"-win-x64.zip";
  string zip=Path.Combine(stage,"runtime.zip");
  progress(label+" • łączenie z Microsoft…");
  using(var response=await client.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,cancel)){
   response.EnsureSuccessStatusCode();
   using(var input=await response.Content.ReadAsStreamAsync())
   using(var output=File.Create(zip))
   using(var idle=CancellationTokenSource.CreateLinkedTokenSource(cancel)){
    byte[] buffer=new byte[131072];long size=0;
    using(idle.Token.Register(()=>input.Dispose())){
     for(;;){
      idle.CancelAfter(60000);
      int n=await input.ReadAsync(buffer,0,buffer.Length,idle.Token);
      if(n==0)break;
      size+=n;if(size>150*1024*1024)throw new InvalidDataException("Nieprawidłowy rozmiar archiwum.");
      await output.WriteAsync(buffer,0,n,cancel);
      progress(label+" • "+(size/1048576)+" MB");
     }
    }
   }
  }
  progress(label+" • sprawdzanie i instalacja…");
  await Task.Run(()=>{
   using(var hash=SHA512.Create())
   using(var file=File.OpenRead(zip)){
    if(!String.Equals(BitConverter.ToString(hash.ComputeHash(file)).Replace("-",""),desktop?Desktop:Core,StringComparison.OrdinalIgnoreCase))
     throw new InvalidDataException("Nieprawidłowa suma SHA-512 pobranego pliku.");
   }
   using(var archive=ZipFile.OpenRead(zip)){
    foreach(var item in archive.Entries){
     cancel.ThrowIfCancellationRequested();
     string dest=Path.GetFullPath(Path.Combine(stage,item.FullName));
     if(!dest.StartsWith(stage+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
     if(item.Name.Length==0)continue;
     Directory.CreateDirectory(Path.GetDirectoryName(dest));
     item.ExtractToFile(dest,true);
    }
   }
   File.Delete(zip);
  },cancel);
 }
 static async Task Install(string dest,Action<string> progress,CancellationToken cancel){
  string stage=dest+"-"+Guid.NewGuid().ToString("N");
  Directory.CreateDirectory(stage);
  try{
   System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
   var handler=new HttpClientHandler();
   Uri proxy;
   if(Uri.TryCreate(Environment.GetEnvironmentVariable("HTTPS_PROXY"),UriKind.Absolute,out proxy)&&proxy.Scheme=="http")
    handler.Proxy=new System.Net.WebProxy(proxy);
   using(var client=new HttpClient(handler){Timeout=TimeSpan.FromMinutes(3)}){
    await Fetch(client,stage,false,progress,cancel);
    await Fetch(client,stage,true,progress,cancel);
   }
   if(!HasRuntime(stage))throw new InvalidDataException("Niekompletne środowisko .NET.");
   cancel.ThrowIfCancellationRequested();
   if(HasRuntime(dest))return;
   if(Directory.Exists(dest))Directory.Move(dest,dest+"-old-"+Guid.NewGuid().ToString("N"));
   Directory.Move(stage,dest);
  }finally{if(Directory.Exists(stage))try{Directory.Delete(stage,true);}catch(IOException){}}
 }
 static bool Setup(){
  using(var form=new Form{Text="VAR Mixer",ClientSize=new Size(500,194),FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterScreen,MaximizeBox=false,BackColor=Color.FromArgb(21,22,26),ForeColor=Color.White,Font=new Font("Segoe UI",10),Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath)})
  using(var cancel=new CancellationTokenSource()){
   var title=new Label{Text="VAR Mixer   /   Pierwsze uruchomienie",Left=20,Top=15,Width=465,Height=30,ForeColor=Color.Orange,Font=new Font("Segoe UI Semibold",13)};
   var body=new Label{Text="Brakuje .NET 8 Desktop. Pobieram składniki Microsoftu (ok. 67 MB) dla Twojego konta Windows.",Left=20,Top=55,Width=460,Height=50};
   var status=new Label{Left=20,Top=121,Width=342,Height=60,ForeColor=Color.Orange};
   var stop=new Button{Text="Anuluj",Left=370,Top=119,Width=106,Height=38,FlatStyle=FlatStyle.Flat};
   form.Controls.AddRange(new Control[]{title,body,status,stop});
   bool running=true;
   stop.Click+=(s,e)=>form.Close();
   form.FormClosing+=(s,e)=>{if(running){e.Cancel=true;cancel.Cancel();status.Text="Anulowanie…";}};
   form.Shown+=async (s,e)=>{
    try{await Install(Local,x=>status.Text=x,cancel.Token);running=false;form.DialogResult=DialogResult.OK;}
    catch(Exception error){
     running=false;
     if(cancel.IsCancellationRequested){form.Close();return;}
     body.Text="Nie udało się zainstalować .NET. Sprawdź połączenie i wolne miejsce, a następnie uruchom VAR Mixer ponownie.";
     status.Text=error.Message;stop.Text="Zakończ";
    }
   };
   return form.ShowDialog()==DialogResult.OK;
  }
 }
 static string Quote(string s){
  if(s.Contains("\""))throw new ArgumentException("Nieprawidłowy argument.");
  return "\""+s+new string('\\',s.Length-s.TrimEnd('\\').Length)+"\"";
 }
 static int Start(string runtime,string[] args){
  var info=new ProcessStartInfo(Path.Combine(Root,"VAR-Mixer.Host.exe"),String.Join(" ",args.Select(Quote))){UseShellExecute=false,WorkingDirectory=Root};
  info.EnvironmentVariables["DOTNET_ROOT_X64"]=runtime;
  info.EnvironmentVariables["DOTNET_ROOT"]=runtime;
  using(var process=Process.Start(info)){
   if(args.Length==0||args[0]=="--tray")return 0;
   process.WaitForExit();return process.ExitCode;
  }
 }
 [STAThread] static int Main(string[] args){
  try{
   Application.EnableVisualStyles();
   if(args.Length==2&&args[0]=="--test-runtime-download"){
    string dest=Path.Combine(Path.GetFullPath(args[1]),Guid.NewGuid().ToString("N"));
    Install(dest,x=>{},CancellationToken.None).GetAwaiter().GetResult();
    return Start(dest,new[]{"--verify-install",Path.Combine(dest,"check.json")});
   }
   string runtime=Find();
   if(runtime==null){
    if(args.Length>0&&(args[0].StartsWith("--test") || args[0]=="--verify-install"))return 2;
    if(!Setup())return 1;
    runtime=Local;
   }
   return Start(runtime,args);
  }catch(Exception e){
   if(args.Length>0&&(args[0].StartsWith("--test") || args[0]=="--verify-install"))Console.Error.WriteLine(e);
   else MessageBox.Show(e.Message,"VAR Mixer",MessageBoxButtons.OK,MessageBoxIcon.Error);
   return 1;
  }
 }
}
