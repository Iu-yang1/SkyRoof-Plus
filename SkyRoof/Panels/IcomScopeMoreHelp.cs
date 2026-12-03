namespace SkyRoof
{
  internal static class IcomScopeMoreHelp
  {
    private static string T(string zh,string en) => SettingsLanguage.Text(zh,en);
    internal static (string Key,string Description)[] Rows =>
    [
      (T("3D 左键拖动","3D left drag"),T("旋转相机","Rotate camera")),
      (T("3D 中键拖动","3D middle drag"),T("平移相机","Pan camera")),
      (T("3D 滚轮","3D wheel"),T("相机缩放","Camera zoom")),
      (T("3D Ctrl + 滚轮","3D Ctrl + wheel"),T("共享频率缩放","Shared frequency zoom")),
      (T("3D Ctrl + 中键拖动","3D Ctrl + middle drag"),T("共享频率平移","Shared frequency pan")),
      (T("3D Shift + 滚轮","3D Shift + wheel"),T("纵向幅度比例","Vertical amplitude scale")),
      (T("3D Alt + 滚轮","3D Alt + wheel"),T("历史回看 ±5 秒","Review history ±5 s")),
      (T("组合/3D 单击","Combined/3D click"),T("锁定等频率切片","Lock frequency slice")),
      (T("组合/3D 双击","Combined/3D double-click"),T("调谐至所选频率","Tune selected frequency")),
      (T("Ctrl + 双击","Ctrl + double-click"),T("通过 RIT 调谐（组合/3D）","Tune via RIT (combined/3D)")),
      ("Home",T("恢复预对齐视角","Restore aligned view")),
      ("F",T("切换正交俯视 / 恢复视角","Toggle top-down / restore view")),
      ("Esc",T("清除锁定切片；弹窗内为关闭","Clear slice; close when dialog is focused")),
      ("Page Up / Page Down",T("历史后退 / 前进 10 秒","Review back / forward 10 s")),
      ("End",T("返回实时频谱","Return to live")),
      (T("2D / 瀑布滚轮","2D / waterfall wheel"),T("频率缩放","Frequency zoom")),
      (T("经典 2D 单击 / 拖动","Classic 2D click / drag"),T("直接调谐","Direct tuning")),
      (T("2D Shift + 滚轮","2D Shift + wheel"),T("缩放后平移频率","Pan zoomed frequency")),
      (T("2D Alt + 滚轮","2D Alt + wheel"),T("接收频率微调（实时主频谱）","Fine tune RX (live main scope)"))
    ];
  }
}
