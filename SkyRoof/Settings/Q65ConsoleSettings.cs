namespace SkyRoof;

public sealed class Q65ConsoleSettings
{
    public string RxDevice { get; set; } = "";
    public string TxDevice { get; set; } = "";
    public string Submode { get; set; } = "60B";
    public int RxHz { get; set; } = 1500;
    public int TxHz { get; set; } = 1500;
    public int Tolerance { get; set; } = 100;
    public int Gain { get; set; } = 25;
    public int Delay { get; set; } = 100;
    public int Drift { get; set; }
    public decimal DialMHz { get; set; } = 432;
    public bool Average { get; set; } = true;
    public bool Ap { get; set; } = true;
    public bool Eme { get; set; } = true;
    public bool Odd { get; set; }
    public bool AutoSequence { get; set; }
    public int Attempts { get; set; } = 5;
    public int Report { get; set; } = -20;
    public int StartHz { get; set; }
    public int SpanHz { get; set; } = 4000;
    public bool SingleClick { get; set; }
    public bool AutoEnableOnSelect { get; set; }
    public bool LogEme { get; set; } = true;
    public int CqColorArgb { get; set; }
    public int DirectedColorArgb { get; set; }
    public int TxColorArgb { get; set; }
    public float MessageFontSize { get; set; } = 9;
    public int WaterfallContrast { get; set; } = 80;
    public bool SaveMessages { get; set; }
    public int SpectrumAverage { get; set; } = 1;
    public int Palette { get; set; }
    public int SpectrumPercent { get; set; } = 25;
    public bool Flatten { get; set; }
    public int BinsPerPixel { get; set; } = 3;
    public bool CumulativeSpectrum { get; set; }
    public Q65DopplerMode DopplerMode { get; set; }
}
