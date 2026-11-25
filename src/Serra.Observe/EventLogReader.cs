using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Serra.Observe;

/// <summary>
/// Minimal Windows Event Log reader over <c>wevtapi.dll</c>, returning rendered event XML. Used instead
/// of System.Diagnostics.Eventing.Reader so it works in the Native AOT CLI.
/// </summary>
public static unsafe partial class EventLogReader
{
    private const uint EvtQueryChannelPath = 0x1;
    private const uint EvtQueryForwardDirection = 0x100;
    private const uint EvtQueryTolerateQueryErrors = 0x1000;
    private const uint EvtRenderEventXml = 1;
    private const int ErrorNoMoreItems = 259;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorEvtChannelNotFound = 15007;

    /// <summary>Reads events from <paramref name="channel"/> matching an XPath query, oldest first.</summary>
    public static IReadOnlyList<string> Query(string channel, string xpath, int max = 2000)
    {
        var query = EvtQuery(0, channel, xpath, EvtQueryChannelPath | EvtQueryForwardDirection | EvtQueryTolerateQueryErrors);
        if (query == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == ErrorEvtChannelNotFound)
            {
                return [];
            }

            throw new Win32Exception(error, $"EvtQuery({channel}) failed");
        }

        var results = new List<string>();
        try
        {
            var handles = stackalloc nint[32];
            while (results.Count < max)
            {
                if (!EvtNext(query, 32, handles, 0, 0, out var returned))
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error == ErrorNoMoreItems)
                    {
                        break;
                    }

                    throw new Win32Exception(error, "EvtNext failed");
                }

                for (var i = 0; i < returned; i++)
                {
                    try
                    {
                        results.Add(Render(handles[i]));
                    }
                    finally
                    {
                        EvtClose(handles[i]);
                    }
                }
            }
        }
        finally
        {
            EvtClose(query);
        }

        return results;
    }

    /// <summary>True when the channel exists and this process can read it.</summary>
    public static bool CanRead(string channel)
    {
        var query = EvtQuery(0, channel, "*", EvtQueryChannelPath);
        if (query == 0)
        {
            return false;
        }

        EvtClose(query);
        return true;
    }

    private static string Render(nint handle)
    {
        uint used = 0;
        uint props;
        var size = 8192u;
        while (true)
        {
            var buffer = new char[size / 2];
            fixed (char* p = buffer)
            {
                if (EvtRender(0, handle, EvtRenderEventXml, size, p, out used, out props))
                {
                    return new string(p, 0, Math.Max(0, ((int)used / 2) - 1));
                }
            }

            if (Marshal.GetLastPInvokeError() != ErrorInsufficientBuffer)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "EvtRender failed");
            }

            size = used + 2;
        }
    }

    [LibraryImport("wevtapi.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint EvtQuery(nint session, string path, string query, uint flags);

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EvtNext(nint resultSet, uint eventsSize, nint* events, uint timeout, uint flags, out uint returned);

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EvtRender(nint context, nint fragment, uint flags, uint bufferSize, char* buffer, out uint bufferUsed, out uint propertyCount);

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EvtClose(nint handle);
}
