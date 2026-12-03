using SkyRoof;
using SkyRoof.Orbit.Contracts;

internal static class ScopeForecastSuite
{
    internal static void Run(IOrbitTrack track,DateTimeOffset utc)
    {
        // A station directly under the reference orbit guarantees visibility
        // without relying on today's TLE or a particular pass schedule.
        var position=track.PredictGeodetic(utc);
        var station=new GroundStationSpec(position.LatitudeDegrees,position.LongitudeDegrees,40);
        var tuning=new IcomScopeForecastTuning(432080000,145900000,100,-50,20,-10)
            { RxCorrection=true,TxCorrection=true };
        var forecast=IcomScopeOrbitForecast.Calculate(new(track,station,tuning),utc.UtcDateTime);
        double maxResidual=0;
        foreach(var point in forecast.Points)
        {
            var observation=track.Observe(station,new DateTimeOffset(point.Utc));
            double factor=observation.RangeRateMetresPerSecond/RadioLinkMath.SpeedOfLightMetresPerSecond;
            var expectedRx=(432080000.0+100)*(1-factor)+20;
            var expectedTx=145900000.0*(1+factor)-50-10;
            if(!point.Valid || !double.IsFinite(point.Rx) || !double.IsFinite(point.Tx))
                throw new InvalidOperationException("Overhead Orekit forecast is invalid.");
            maxResidual=Math.Max(maxResidual,Math.Max(Math.Abs(point.Rx-expectedRx),Math.Abs(point.Tx-expectedTx)));
        }
        double curvature=Math.Abs(forecast.Points[4].Rx-2*forecast.Points[14].Rx+forecast.Points[24].Rx);
        if(maxResidual>1e-5 || curvature<1e-5)
            throw new InvalidOperationException($"Orekit scope forecast residual={maxResidual} Hz, curvature={curvature} Hz");
        Console.WriteLine($"Orekit scope forecast: {forecast.Points.Length} propagated epochs, residual={maxResidual:E3} Hz, curvature={curvature:F6} Hz");
    }
}
