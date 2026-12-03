using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using SkyRoof;
using Xunit;

namespace VE3NEA.Dsp.Tests;

public sealed class IcomScopeMoreDialogTests
{
  [Theory]
  [InlineData(0,0,1920,1080)]
  [InlineData(-1920,0,1920,1080)]
  [InlineData(1920,120,800,600)]
  public void DialogCentersOnCorrectMonitor(int x,int y,int w,int h)
  {
    var area=new Rectangle(x,y,w,h);
    var actual=IcomScopeMoreDialog.CenteredBounds(area,area,new Size(570,650));
    Assert.True(area.Contains(actual));
    Assert.Equal(area.Left+(area.Width-actual.Width)/2,actual.Left);
    Assert.Equal(area.Top+(area.Height-actual.Height)/2,actual.Top);
  }

  [Fact]
  public void HelpIncludesCameraSelectionAndHistoryKeys()
  {
    var rows=IcomScopeMoreHelp.Rows;
    foreach(string key in new[]{"Home","F","Esc","Page Up / Page Down","End"})
      Assert.Contains(rows,row=>row.Key==key);
    Assert.Contains(rows,row=>row.Key.Contains("Ctrl") && row.Key.Contains("+"));
  }

  [Fact]
  public void BorderlessOwnerCanOpenAndCloseMoreRepeatedly()
  {
    Exception? failure=null;
    var thread=new Thread(()=>
    {
      try
      {
        using var owner=new Form { FormBorderStyle=FormBorderStyle.None, ShowInTaskbar=false,
          StartPosition=FormStartPosition.Manual, Bounds=Screen.PrimaryScreen!.Bounds, TopMost=true };
        owner.Show();
        for(int i=0;i<3;i++)
        {
          using var dialog=new IcomScopeMoreDialog();
          int opacity=12;
          var control=dialog.AddNumber("Opacity",12,(0,100),value=>opacity=value);
          dialog.Shown+=(_,_)=>dialog.BeginInvoke((Action)(()=>
          {
            try
            {
              Assert.Same(owner,dialog.Owner);
              Assert.True(dialog.Visible);
              Assert.True(Screen.FromControl(owner).Bounds.Contains(dialog.Bounds));
              control.Value=27;
              Assert.Equal(27,opacity);
            }
            catch(Exception ex) { failure=ex; }
            finally { dialog.DialogResult=DialogResult.OK; }
          }));
          Assert.Equal(DialogResult.OK,dialog.ShowCentered(owner));
        }
        owner.Close();
      }
      catch(Exception ex) { failure=ex; }
    });
    thread.IsBackground=true;
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
    Assert.Null(failure);
  }
}
