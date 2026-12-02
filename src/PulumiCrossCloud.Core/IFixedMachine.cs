using System.Collections.Immutable;
using Pulumi;

namespace PulumiCrossCloud.Core;

/// <summary>One individually managed host with a stable Pulumi identity.</summary>
public interface IFixedMachine : ICloudResource
{
    /// <summary>Public addresses currently assigned to this host.</summary>
    Output<ImmutableArray<string>> PublicAddresses { get; }
}

/// <summary>Provisions one machine per declaration using provider-specific hardware and boot settings.</summary>
public interface IFixedMachineFactory<in TArgs>
{
    /// <summary>Creates one named host from native provisioning arguments. Per-call Pulumi options override factory defaults.</summary>
    IFixedMachine CreateMachine(string name, TArgs args, CustomResourceOptions? options = null);
}
