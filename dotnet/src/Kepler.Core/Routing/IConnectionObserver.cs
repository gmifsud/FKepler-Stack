using Kepler.Registry;

namespace Kepler.Routing;

/// <summary>Port: hears of instances that cannot be reached, or do not answer. Calls go to the others meanwhile, so nobody else would notice.</summary>
public interface IConnectionObserver
{
    /// <summary>There is a connection after a <see cref="Lost"/>, and it has lasted for a while.</summary>
    void Connected(InstanceId instance);

    /// <summary>There is no connection any more, or never was. Told once until <see cref="Connected"/>, however many attempts follow.</summary>
    void Lost(InstanceId instance, Exception failure);

    /// <summary>The instance gets no more calls to a service, because it did not answer several in a row.</summary>
    void Suspended(ServiceKey service, InstanceId instance);

    /// <summary>It has answered a trial call after <see cref="Suspended"/>, and gets its share again.</summary>
    void Resumed(ServiceKey service, InstanceId instance);
}
