namespace SkyRoof.Remote.Host.Realtime;

public sealed partial class StationControlHub
{
    public async Task<RemoteRotatorPosition> GetRotatorPosition()
    {
        await VerifyCurrentSessionAsync(requireOperator: false);
        return await device.ReadRotatorAsync(Context.ConnectionAborted);
    }

    public async Task<RemoteRotatorPosition> PointRotator(double az, double el)
    {
        await VerifyCurrentSessionAsync(requireOperator: true);
        return await device.PointRotatorAsync(az, el, Context.ConnectionAborted);
    }

    public async Task<RemoteRotatorPosition> ParkRotator(RemoteParkWaypoint[] waypoints)
    {
        await VerifyCurrentSessionAsync(requireOperator: true);
        return await device.ParkRotatorAsync(waypoints, Context.ConnectionAborted);
    }

    public async Task<RemoteRc3040sManagement> ManageRc3040s(string operation, int speedRaw,
        string expectedFirmware, string expectedIdSuffix, double measuredAzimuth, double measuredElevation)
    {
        await VerifyCurrentSessionAsync(requireOperator: true);
        return await device.ManageRc3040sAsync(new SkyRoof.Remote.Ipc.Rc3040sManagementRequest
        {
            Operation = operation, SpeedRaw = speedRaw, ExpectedFirmware = expectedFirmware,
            ExpectedIdSuffix = expectedIdSuffix, MeasuredAzimuth = measuredAzimuth,
            MeasuredElevation = measuredElevation
        }, Context.ConnectionAborted);
    }

    public async Task<RemoteRotatorPosition> StopRotator()
    {
        await VerifyCurrentSessionAsync(requireOperator: true);
        return await device.StopRotatorAsync(Context.ConnectionAborted);
    }
}
