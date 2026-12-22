using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ScreenTranslate.Core;

/// <summary>
/// Processor cores. Two threads on one core mostly take turns in heavy arithmetic, and slow cores can hold fast ones
/// up. How much depends on the processor, so the best number of threads is measured among a few candidates.
/// </summary>
public static partial class Cpu
{
    static Cpu()
    {
        int logical = Environment.ProcessorCount;
        var classes = OperatingSystem.IsWindows() ? WindowsCores() : LinuxCores();
        if (classes.Count == 0) classes = [.. Enumerable.Repeat(0, logical)];
        PhysicalCores = Math.Clamp(classes.Count, 1, logical);
        FastCores = Math.Clamp(classes.Count(c => c == classes.Max()), 1, PhysicalCores);
        ThreadChoices = [.. new[] { FastCores, PhysicalCores, logical }.Distinct()];
    }

    public static int PhysicalCores { get; }

    /// <summary>Only the performance cores where a processor has two kinds, otherwise all of them.</summary>
    public static int FastCores { get; }

    /// <summary>Numbers of threads worth trying: performance cores, all cores, all logical processors.</summary>
    public static IReadOnlyList<int> ThreadChoices { get; }

    /// <summary>One entry per core: its efficiency class, higher is faster.</summary>
    private static List<int> WindowsCores()
    {
        const int processorCore = 0;
        uint size = 0;
        GetLogicalProcessorInformationEx(processorCore, null, ref size);
        var buffer = new byte[size];
        var cores = new List<int>();
        if (size == 0 || !GetLogicalProcessorInformationEx(processorCore, buffer, ref size)) return cores;
        // Each record: relationship (4 bytes), record size (4), flags (1), efficiency class (1), ...
        for (int at = 0; at < size; at += BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(at + 4))) cores.Add(buffer[at + 9]);
        return cores;
    }

    private static List<int> LinuxCores()
    {
        var cores = new Dictionary<string, int>();
        for (int i = 0; i < Environment.ProcessorCount; i++)
        {
            string cpu = $"/sys/devices/system/cpu/cpu{i}/";
            if (!File.Exists(cpu + "topology/thread_siblings_list")) return [];
            string capacity = cpu + "cpu_capacity";
            cores[File.ReadAllText(cpu + "topology/thread_siblings_list")] =
                File.Exists(capacity) ? int.Parse(File.ReadAllText(capacity), CultureInfo.InvariantCulture) : 0;
        }
        return [.. cores.Values];
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLogicalProcessorInformationEx(int relationship, [Out] byte[]? buffer, ref uint length);
}
