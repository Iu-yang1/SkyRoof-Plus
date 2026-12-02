using System.Reflection;
using System.Runtime.CompilerServices;
using SkyRoof;

namespace VE3NEA.Dsp.Tests;

// Pure UI fixture: preserve the original no-device/no-palette construction.
// Explicitly supply the station state now owned separately from Context.
internal static class DesktopContextFixture
{
    internal static Context Create()
    {
        var context = (Context)RuntimeHelpers.GetUninitializedObject(typeof(Context));
        var state = (StationRuntimeState)RuntimeHelpers.GetUninitializedObject(typeof(StationRuntimeState));
        state.Settings = new Settings();
        state.RecordingSelectionProvider = () => new(null, null, null, "", null);
        var field = typeof(Context).GetField("<Runtime>k__BackingField",
            BindingFlags.Instance | BindingFlags.NonPublic);
        if (field is null) throw new InvalidOperationException("Context runtime field not found.");
        field.SetValue(context, state);
        return context;
    }
}
