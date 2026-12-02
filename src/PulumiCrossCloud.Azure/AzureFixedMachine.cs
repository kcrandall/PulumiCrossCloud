using System.Collections.Immutable;
using Pulumi;
using Pulumi.AzureNative.Compute;
using Pulumi.AzureNative.Network;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.Azure;

internal sealed class AzureFixedMachine(string name, VirtualMachine vm, ProviderResource? provider)
    : IFixedMachine
{
    private readonly InvokeOptions _invokeOptions = new() { Parent = vm, Provider = provider };
    private Output<ImmutableArray<string>>? _publicAddresses;

    public string Name => name;
    public Output<string> Arn => vm.Id;
    public CloudProvider Provider => CloudProvider.Azure;

    // Azure returns NIC references on the VM. Read networking resources only when requested.
    public Output<ImmutableArray<string>> PublicAddresses =>
        _publicAddresses ??= Output
            .Tuple(vm.Id, vm.NetworkProfile)
            .Apply(async vmState =>
            {
                var addresses = ImmutableArray.CreateBuilder<string>();
                var (_, networkProfile) = vmState;
                if (networkProfile is null || networkProfile.NetworkInterfaces.IsDefaultOrEmpty)
                    return ImmutableArray<string>.Empty;

                foreach (var nic in networkProfile.NetworkInterfaces)
                {
                    var (group, nicName) = ParseNetworkResourceId(nic.Id);
                    var networkInterface = await GetNetworkInterface.InvokeAsync(
                        new() { ResourceGroupName = group, NetworkInterfaceName = nicName },
                        _invokeOptions
                    );
                    if (networkInterface.IpConfigurations.IsDefaultOrEmpty)
                        continue;

                    foreach (var config in networkInterface.IpConfigurations)
                    {
                        if (config.PublicIPAddress?.Id is not { } id)
                            continue;

                        var (ipGroup, ipName) = ParseNetworkResourceId(id);
                        var ip = await GetPublicIPAddress.InvokeAsync(
                            new() { ResourceGroupName = ipGroup, PublicIpAddressName = ipName },
                            _invokeOptions
                        );
                        if (!string.IsNullOrWhiteSpace(ip.IpAddress))
                            addresses.Add(ip.IpAddress);
                    }
                }
                return addresses.ToImmutable();
            });

    private static (string ResourceGroup, string Name) ParseNetworkResourceId(string? id)
    {
        // Network interfaces and public IPs are both top-level ARM resources.
        var segments = id?.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (
            segments is not { Length: 8 }
            || !segments[2].Equals("resourceGroups", StringComparison.OrdinalIgnoreCase)
        )
            throw new InvalidOperationException(
                $"Expected an Azure network resource ID, got '{id}'."
            );

        return (segments[3], segments[7]);
    }
}
