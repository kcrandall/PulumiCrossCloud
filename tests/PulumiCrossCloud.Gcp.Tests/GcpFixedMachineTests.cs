using Pulumi;
using Pulumi.Gcp.Compute;
using Pulumi.Gcp.Compute.Inputs;
using Pulumi.Testing;
using PulumiCrossCloud.Core;

namespace PulumiCrossCloud.Gcp.Tests;

public sealed class GcpFixedMachineTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InstanceExposesOnlyExternalAddresses(bool publicNic)
    {
        var mocks = new InstanceMocks(publicNic);
        string[]? addresses = null;
        string? resourceId = null;

        await Deployment.TestAsync(
            mocks,
            new TestOptions { IsPreview = false },
            () =>
            {
                var provider = new Pulumi.Gcp.Provider("explicit");
                IFixedMachineFactory<InstanceArgs> factory = new GcpCloudResourceFactory(provider);
                var machine = factory.CreateMachine(
                    "web",
                    new InstanceArgs
                    {
                        MachineType = "e2-micro",
                        BootDisk = new InstanceBootDiskArgs { Source = "boot-disk" },
                        NetworkInterfaces =
                        {
                            new InstanceNetworkInterfaceArgs { Network = "default" },
                        },
                    }
                );
                machine.PublicAddresses.Apply(value => addresses = value.ToArray());
                machine.Arn.Apply(value => resourceId = value);
            }
        );

        Assert.Equal(publicNic ? ["203.0.113.2", "2001:db8::1"] : Array.Empty<string>(), addresses);
        Assert.Equal("web-id", resourceId);
    }

    private sealed class InstanceMocks(bool publicNic) : IMocks
    {
        public Task<(string? id, object state)> NewResourceAsync(MockResourceArgs args)
        {
            var state = args.Inputs.ToDictionary();
            if (args.Type == "gcp:compute/instance:Instance")
            {
                Assert.Contains("pulumi:providers:gcp::explicit::", args.Provider);
                Assert.Equal("e2-micro", state["machineType"]);
                var nic = new Dictionary<string, object> { ["networkIp"] = "10.0.0.5" };
                if (publicNic)
                {
                    nic["accessConfigs"] = new[]
                    {
                        new Dictionary<string, object> { ["natIp"] = "203.0.113.2" },
                    };
                    nic["ipv6AccessConfigs"] = new[]
                    {
                        new Dictionary<string, object> { ["externalIpv6"] = "2001:db8::1" },
                    };
                }
                state["networkInterfaces"] = new[] { nic };
            }
            return Task.FromResult<(string?, object)>(($"{args.Name}-id", state));
        }

        public Task<object> CallAsync(MockCallArgs args) => throw new NotSupportedException();
    }
}
