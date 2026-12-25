namespace Kepler.Serving;

/// <summary>Port: hears of code of the application that fails when its work is cancelled. Nobody else would.</summary>
public interface ICancellationObserver
{
    /// <summary>Code that the application had registered for the end of its work threw an exception.</summary>
    void CancellationFailed(Exception failure);
}
