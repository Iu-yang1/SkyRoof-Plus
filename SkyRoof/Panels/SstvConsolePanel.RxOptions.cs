using System;
using System.Windows.Forms;
using SkyRoof.SSTV;

namespace SkyRoof;

public sealed partial class SstvConsolePanel
{
    private void AddAdvancedRxControls(FlowLayoutPanel layout)
    {
        Add("Sstv.ManagedNative", receiveSession.ManagedNative, value => receiveSession.ManagedNative = value);
        Add("Sstv.AutoSyncStart", receiveSession.AutoStartBySync, value => receiveSession.AutoStartBySync = value);
        Add("Sstv.AutoRestart", receiveSession.AutoRestart, value => receiveSession.AutoRestart = value);
        Add("Sstv.AutoStop", receiveSession.AutoStop, value => receiveSession.AutoStop = value);

        void Add(string key, bool selected, Action<bool> apply)
        {
            var check = new CheckBox { AutoSize = true, Text = UiLocalizationService.Get(key), Checked = selected };
            check.CheckedChanged += (_, _) => apply(check.Checked);
            layout.Controls.Add(check);
        }
    }
}
