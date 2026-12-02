using Pulumi;
using Pulumi.AzureNative.Compute;
using Pulumi.AzureNative.Compute.Inputs;
using Pulumi.Testing;
using PulumiCrossCloud.Azure;
using PulumiCrossCloud.Core;
using AzureProvider = Pulumi.AzureNative.Provider;

namespace PulumiCrossCloud.Provider.Tests;

public sealed class AzureMachineTests
{
    private const string NetworkPrefix =
        "/subscriptions/test/resourceGroups/network/providers/Microsoft.Network/";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadsAttachedPublicAddressesUsingTheMachineProvider(bool publicNetwork)
    {
        var mocks = new AzureMocks(publicNetwork);
        string[]? publicAddresses = null;
        string? machineId = null;
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () =>
            {
                var machine = CreateMachine();
                Assert.Equal(CloudProvider.Azure, machine.Provider);
                machine.Arn.Apply(value => machineId = value);
                machine.PublicAddresses.Apply(ips => publicAddresses = ips.ToArray());
            }
        );
        Assert.Equal("worker-id", machineId);
        Assert.Equal(
            publicNetwork
                ? ["203.0.113.12", "2001:db8::12", "203.0.113.13"]
                : Array.Empty<string>(),
            publicAddresses
        );
    }

    [Fact]
    public async Task PreviewDefersNetworkReadsWhileTheVmIdIsUnknown()
    {
        var mocks = new AzureMocks(publicNetwork: true, isPreview: true);
        bool addressesResolved = false;
        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = true },
            () =>
            {
                CreateMachine().PublicAddresses.Apply(_ => addressesResolved = true);
            }
        );
        Assert.False(addressesResolved);
        Assert.Equal(0, mocks.NetworkReads);
    }

    private static IFixedMachine CreateMachine()
    {
        IFixedMachineFactory<VirtualMachineArgs> factory = new AzureCloudResourceFactory(
            provider: new AzureProvider("factory-default")
        );
        return factory.CreateMachine(
            "worker",
            new VirtualMachineArgs
            {
                ResourceGroupName = "compute",
                NetworkProfile = new NetworkProfileArgs
                {
                    NetworkInterfaces =
                    {
                        new NetworkInterfaceReferenceArgs
                        {
                            Id = NetworkPrefix + "networkInterfaces/front",
                        },
                        new NetworkInterfaceReferenceArgs
                        {
                            Id = NetworkPrefix + "networkInterfaces/back",
                        },
                    },
                },
            },
            new CustomResourceOptions { Provider = new AzureProvider("machine-override") }
        );
    }

    private sealed class AzureMocks(bool publicNetwork, bool isPreview = false) : IMocks
    {
        public int NetworkReads { get; private set; }

        public Task<(string? id, object state)> NewResourceAsync(MockResourceArgs args)
        {
            if (args.Type == "azure-native:compute:VirtualMachine")
            {
                Assert.Contains("pulumi:providers:azure-native::machine-override::", args.Provider);
                if (isPreview)
                    return Task.FromResult<(string?, object)>((null, args.Inputs));
            }
            return Task.FromResult<(string?, object)>(($"{args.Name}-id", args.Inputs));
        }

        public Task<object> CallAsync(MockCallArgs args)
        {
            NetworkReads++;
            Assert.Contains("pulumi:providers:azure-native::machine-override::", args.Provider);
            Assert.Equal("network", args.Args["resourceGroupName"]);
            if (args.Token == "azure-native:network:getNetworkInterface")
            {
                var configs = new List<Dictionary<string, object>> { new() };
                if (publicNetwork)
                {
                    var nic = (string)args.Args["networkInterfaceName"];
                    configs.Add(PublicIpReference(nic + "-v4"));
                    if (nic == "front")
                        configs.Add(PublicIpReference(nic + "-v6"));
                }
                return Task.FromResult<object>(
                    new Dictionary<string, object> { ["ipConfigurations"] = configs }
                );
            }
            Assert.Equal("azure-native:network:getPublicIPAddress", args.Token);
            var address = args.Args["publicIpAddressName"] switch
            {
                "front-v4" => "203.0.113.12",
                "front-v6" => "2001:db8::12",
                "back-v4" => "203.0.113.13",
                var name => throw new InvalidOperationException(
                    $"Unexpected public IP name '{name}'."
                ),
            };
            return Task.FromResult<object>(
                new Dictionary<string, object> { ["ipAddress"] = address }
            );
        }

        private static Dictionary<string, object> PublicIpReference(string name) =>
            new()
            {
                ["publicIPAddress"] = new Dictionary<string, object>
                {
                    ["id"] = NetworkPrefix + "publicIPAddresses/" + name,
                },
            };
    }
}
