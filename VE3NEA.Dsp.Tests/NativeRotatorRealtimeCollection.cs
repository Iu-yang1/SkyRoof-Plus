using Xunit;

namespace VE3NEA.Dsp.Tests;

// These tests exercise real TCP deadlines and child process ownership.
// Do not schedule CPU-intensive DSP fixtures concurrently with this collection.
[CollectionDefinition("Native rotator real-time loopback", DisableParallelization = true)]
public sealed class NativeRotatorRealtimeCollection { }
