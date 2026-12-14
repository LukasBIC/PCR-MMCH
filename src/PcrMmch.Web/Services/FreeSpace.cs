namespace PcrMmch.Web.Services;

/// <summary>Volné místo na oddílu úložiště (rozhraní kvůli testům).</summary>
public interface IFreeSpaceProbe
{
    long AvailableBytes(string path);
}

public class DriveFreeSpaceProbe : IFreeSpaceProbe
{
    public long AvailableBytes(string path) => new DriveInfo(Path.GetFullPath(path)).AvailableFreeSpace;
}
