using System;
using System.Runtime.InteropServices;

namespace PulseRoute;

/// <summary>
/// Minimalny, bezpieczny test obecności interfejsu WDM-KS. Nie otwiera strumienia
/// ani nie przejmuje urządzeń; właściwy routing KS wymaga wybrania konkretnego
/// pina i formatu z topologii sterownika.
/// </summary>
public static class KernelStreamingProbe
{
    private static readonly Guid KscategoryAudio = new("6994AD04-93EF-11D0-A3CC-00A0C9223196");
    private const uint GenericRead = 0x80000000;

    [DllImport("ksuser.dll", ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    private static extern int KsOpenDefaultDevice(ref Guid category, uint access, out IntPtr deviceHandle);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    public static bool IsAvailable(out string detail)
    {
        detail = "";
        try
        {
            var category = KscategoryAudio;
            var hr = KsOpenDefaultDevice(ref category, GenericRead, out var handle);
            if (hr >= 0 && handle != IntPtr.Zero)
            {
                CloseHandle(handle);
                detail = "Interfejs ksuser.dll odpowiada; routing wymaga wyboru pina WDM-KS.";
                return true;
            }
            detail = $"KsOpenDefaultDevice zwrócił HRESULT 0x{hr:X8}.";
            return false;
        }
        catch (Exception ex)
        {
            detail = ex is EntryPointNotFoundException
                ? "Ta wersja Windows nie eksportuje funkcji sondy ksuser.dll; nie oznacza to awarii WDM-KS."
                : ex.Message;
            return false;
        }
    }
}
