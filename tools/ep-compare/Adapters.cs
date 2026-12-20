using System.Runtime.InteropServices;

namespace EpCompare;

/// <summary>A GPU as DXGI describes it.</summary>
/// <param name="Index">Its place in DXGI's default order, which is the device number DirectML takes.</param>
/// <param name="PerformanceRank">Its place in DXGI's high-performance order: 0 is the card to prefer.</param>
/// <param name="Luid">Names the adapter in the Windows GPU counters, as <c>0xHIGH_0xLOW</c>.</param>
internal sealed record Adapter(
    int Index, int PerformanceRank, string Name, uint VendorId, long DedicatedMiB, string Luid, string Driver)
{
    public bool IsNvidia => VendorId == 0x10DE;

    public override string ToString() => $"{Name} ({DedicatedMiB:N0} MiB, driver {Driver})";
}

internal static unsafe class Adapters
{
    // Positions in the COM vtables of IDXGIFactory6 and IDXGIAdapter1.
    private const int ReleaseSlot = 2, EnumAdapters1Slot = 12, EnumByPreferenceSlot = 29;
    private const int CheckInterfaceSupportSlot = 9, GetDesc1Slot = 10;
    private const int HighPerformance = 2;
    private const uint SoftwareAdapter = 2;

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(in Guid iid, out IntPtr factory);

    /// <summary>The hardware adapters, in DXGI's default order.</summary>
    public static IReadOnlyList<Adapter> List()
    {
        var factory6 = new Guid("c1b6694f-ff09-44a9-b03c-77900a0a1d17");
        var adapter1 = new Guid("29038f61-3839-4626-91fd-086879011a05");
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(in factory6, out var factory));
        try
        {
            var table = *(IntPtr**)factory;
            var rank = new Dictionary<string, int>();
            IntPtr found;
            for (uint i = 0; ((delegate* unmanaged[Stdcall]<IntPtr, uint, int, Guid*, IntPtr*, int>)table[EnumByPreferenceSlot])(factory, i, HighPerformance, &adapter1, &found) == 0; i++)
                rank[Describe(found, (int)i).Adapter.Luid] = (int)i;

            var adapters = new List<Adapter>();
            for (uint i = 0; ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)table[EnumAdapters1Slot])(factory, i, &found) == 0; i++)
            {
                var (adapter, flags) = Describe(found, (int)i);
                if ((flags & SoftwareAdapter) == 0)
                    adapters.Add(adapter with { PerformanceRank = rank.GetValueOrDefault(adapter.Luid, int.MaxValue) });
            }

            return adapters;
        }
        finally
        {
            Release(factory);
        }
    }

    /// <summary>
    /// The adapter asked for by number or by part of its name; with nothing asked for, the one Windows
    /// ranks highest for performance. On a hybrid laptop that is the discrete card, and adapter 0 is not.
    /// </summary>
    public static Adapter Choose(IReadOnlyList<Adapter> adapters, string? wanted)
    {
        if (adapters.Count == 0)
            throw new UsageException("No hardware GPU was found.");
        if (string.IsNullOrWhiteSpace(wanted))
            return adapters.MinBy(a => a.PerformanceRank)!;
        if (int.TryParse(wanted, out var index))
            return adapters.FirstOrDefault(a => a.Index == index) ?? throw new UsageException($"There is no adapter {index}.");

        var matches = adapters.Where(a => a.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count == 1
            ? matches[0]
            : throw new UsageException($"\"{wanted}\" matches {matches.Count} adapters. Run ep-compare adapters to see them.");
    }

    /// <summary>Reads the adapter's description, and releases it.</summary>
    private static (Adapter Adapter, uint Flags) Describe(IntPtr adapter, int index)
    {
        try
        {
            var table = *(IntPtr**)adapter;
            // DXGI_ADAPTER_DESC1 on x64: a 128-character name, four ids, three sizes, the LUID, then flags.
            var d = stackalloc byte[320];
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)table[GetDesc1Slot])(adapter, d));

            var dxgiDevice = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            long version = 0;
            var known = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, long*, int>)table[CheckInterfaceSupportSlot])(adapter, &dxgiDevice, &version) == 0;
            var driver = known
                ? $"{version >> 48 & 0xFFFF}.{version >> 32 & 0xFFFF}.{version >> 16 & 0xFFFF}.{version & 0xFFFF}"
                : "unknown";

            return (new Adapter(
                index, int.MaxValue, new string((char*)d).Trim(), *(uint*)(d + 256),
                *(long*)(d + 272) / (1024 * 1024), $"0x{*(uint*)(d + 300):X8}_0x{*(uint*)(d + 296):X8}", driver), *(uint*)(d + 304));
        }
        finally
        {
            Release(adapter);
        }
    }

    private static void Release(IntPtr unknown) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)unknown)[ReleaseSlot])(unknown);
}
