using System.Runtime.InteropServices;
using System.IO;
using System.Text.Json;

namespace LanternNetwork.Wpf;

internal static class NativeBridge
{
    private static readonly string LibraryPath = Path.Combine(AppContext.BaseDirectory, "Lantern.Native.dll");
    private static readonly nint Library = NativeLibrary.Load(LibraryPath);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint StringResult();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint StringArg(nint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int PingFn(nint value, int timeout);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ProbeFn(nint value, int port, int timeout);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint CheckFn(nint value, int port, int timeout);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint ScanFn(nint value, int start, int end, int timeout);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint TraceFn(nint value, int hops, int probes, int timeout);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DhcpStartFn(nint ip,nint first,nint last,nint mask,nint router,nint dns,int lease);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DhcpStopFn(nint ip);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FreeFn(nint value);
    private static T Get<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(Library,name));
    private static nint Utf8(string value) => Marshal.StringToCoTaskMemUTF8(value);
    private static string Take(nint value) { try { return Marshal.PtrToStringUTF8(value) ?? ""; } finally { if(value!=0) Get<FreeFn>("lantern_free")(value); } }
    private static nint Arg(string value, Func<nint,nint> call) { var p=Utf8(value); try{return call(p);}finally{Marshal.FreeCoTaskMem(p);} }
    public static JsonDocument Interfaces() => JsonDocument.Parse(Take(Get<StringResult>("lantern_interfaces")()));
    public static int Ping(string ip,int timeout=700) { var p=Utf8(ip);try{return Get<PingFn>("lantern_ping")(p,timeout);}finally{Marshal.FreeCoTaskMem(p);} }
    public static bool Probe(string ip,int port,int timeout=180) { var p=Utf8(ip);try{return Get<ProbeFn>("lantern_tcp_probe")(p,port,timeout)==1;}finally{Marshal.FreeCoTaskMem(p);} }
    public static JsonDocument Check(string host,int port,int timeout) => JsonDocument.Parse(Take(Arg(host,p=>Get<CheckFn>("lantern_tcp_check")(p,port,timeout))));
    public static JsonDocument Scan(string ip,int start,int end,int timeout) => JsonDocument.Parse(Take(Arg(ip,p=>Get<ScanFn>("lantern_tcp_scan")(p,start,end,timeout))));
    public static JsonDocument Trace(string host) => JsonDocument.Parse(Take(Arg(host,p=>Get<TraceFn>("lantern_trace")(p,20,1,900))));
    public static int DhcpStart(string ip,string first,string last,string mask,string router,string dns,int lease) { var a=Utf8(ip);var b=Utf8(first);var c=Utf8(last);var d=Utf8(mask);var e=Utf8(router);var f=Utf8(dns);try{return Get<DhcpStartFn>("lantern_dhcp_start")(a,b,c,d,e,f,lease);}finally{foreach(var p in new[]{a,b,c,d,e,f})Marshal.FreeCoTaskMem(p);} }
    public static int DhcpStop(string ip) { var p=Utf8(ip);try{return Get<DhcpStopFn>("lantern_dhcp_stop")(p);}finally{Marshal.FreeCoTaskMem(p);} }
    public static string DhcpError(string ip)=>Take(Arg(ip,p=>Get<StringArg>("lantern_dhcp_error")(p)));
    public static JsonDocument DhcpLeases()=>JsonDocument.Parse(Take(Get<StringResult>("lantern_dhcp_leases")()));
}
