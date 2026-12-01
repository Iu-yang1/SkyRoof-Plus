using System;
using System.Reflection;
using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class StationRuntimeBoundaryTests
{
    [Fact]
    public void StationStateAndRuntimeDoNotStoreDesktopFormsOrPanels()
    {
        foreach (var type in new[] { typeof(StationRuntimeState), typeof(LegacyStationRuntime),
            typeof(CatControl), typeof(AutoSelector), typeof(RecordingManager), typeof(PassRebuildCoordinator),
            typeof(SkyRoof.SSTV.SstvTransmitSession), typeof(SatellitePasses), typeof(LoggerInterface),
            typeof(IcomDirectLanMediaOwner), typeof(AmsatStatusLoader) })
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                Assert.NotEqual(typeof(Context), field.FieldType);
                Assert.False(typeof(System.Windows.Forms.Control).IsAssignableFrom(field.FieldType),
                    $"{type.Name}.{field.Name} holds a desktop control.");
            }
        }
    }

    [Fact]
    public void PresentationCanBindExistingRuntimeWithoutCreatingAnotherDeviceOwner()
    {
        var runtime = new StationRuntimeState();
        var presentation = new Context(runtime);
        Assert.Same(runtime, presentation.Runtime);
        Assert.Same(runtime.CatControl, presentation.CatControl);
        Assert.Same(runtime.Settings, presentation.Settings);
        Assert.Same(runtime.AutoSelector, presentation.AutoSelector);
        Assert.Null(presentation.PresentationOrNull);
    }

    [Fact]
    public void DesktopContextDoesNotStoreConcreteMainForm()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        Assert.DoesNotContain(typeof(Context).GetFields(flags), field =>
            typeof(MainForm).IsAssignableFrom(field.FieldType));
        Assert.DoesNotContain(typeof(DesktopPresentationBindings).GetFields(flags), field =>
            typeof(MainForm).IsAssignableFrom(field.FieldType));
        Assert.Equal(typeof(System.Windows.Forms.Form), typeof(DesktopPresentationBindings).GetProperty("Owner", flags)?.PropertyType);
    }

    [Fact]
    public void PassPredictionOwnershipIsIndependentOfMainForm()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        Assert.Null(typeof(MainForm).GetField("groupPassCache", flags));
        Assert.Null(typeof(MainForm).GetField("hamPassCancellation", flags));
        Assert.True(PassRebuildCoordinator.CanRetainGroupPassesDuringRefresh("same", "same"));
        Assert.False(PassRebuildCoordinator.CanRetainGroupPassesDuringRefresh("old", "new"));
    }

    [Fact]
    public void WidebandSpectrumIsOwnedByRuntimeInsteadOfForm()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        Assert.Null(typeof(MainForm).GetField("WidebandSpectrumAnalyzer", flags));
        Assert.NotNull(typeof(LegacyStationRuntime).GetProperty("WidebandSpectrumAnalyzer", flags));
    }

    [Fact]
    public void RecordingMetadataUsesValueSnapshotWithoutDesktop()
    {
        var events = new RecordingEvents();
        events.Start(new RecordingSelection("SAT", 12345, "FM", "tx-a", "FM"));
        Assert.Single(events.Events);
        Assert.Equal(12345, events.Events[0].NoradId);
        Assert.True(events.RememberChanges(new RecordingSelection("SAT", 12345, "FM", "tx-a", "USB")));
        Assert.Equal("mode", events.Events[1].EventType);
        Assert.Equal("USB", events.Events[1].Mode);
        Assert.False(events.RememberChanges(new RecordingSelection("SAT", 12345, "FM", "tx-a", "USB")));
    }
}
