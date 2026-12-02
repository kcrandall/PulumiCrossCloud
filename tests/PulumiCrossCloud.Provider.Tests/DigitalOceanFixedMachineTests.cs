using Pulumi;
using Pulumi.DigitalOcean;
using Pulumi.Testing;
using PulumiCrossCloud.Core;
using PulumiCrossCloud.DigitalOcean;

namespace PulumiCrossCloud.Provider.Tests;

public sealed class DigitalOceanFixedMachineTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DropletExposesAssignedPublicAddresses(bool ipv6)
    {
        string[]? addresses = null;
        string? resourceId = null;
        await Deployment.TestAsync(
            new DropletMocks(ipv6),
            new TestOptions { IsPreview = false },
            () =>
            {
                IFixedMachineFactory<DropletArgs> factory = new DigitalOceanCloudResourceFactory();
                var machine = factory.CreateMachine(
                    "web",
                    new DropletArgs
                    {
                        Image = "ubuntu-24-04-x64",
                        Region = "nyc3",
                        Size = "s-1vcpu-1gb",
                        Ipv6 = ipv6,
                    }
                );
                machine.PublicAddresses.Apply(value => addresses = value.ToArray());
                machine.Arn.Apply(value => resourceId = value);
            }
        );

        Assert.Equal(ipv6 ? ["198.51.100.1", "2001:db8::1"] : new[] { "198.51.100.1" }, addresses);
        Assert.Equal("web-id", resourceId);
    }

    private sealed class DropletMocks(bool ipv6) : IMocks
    {
        public Task<(string? id, object state)> NewResourceAsync(MockResourceArgs args)
        {
            var state = args.Inputs.ToDictionary();
            if (args.Type == "digitalocean:index/droplet:Droplet")
            {
                Assert.Contains(
                    "pulumi:providers:digitalocean::digitalocean-provider::",
                    args.Provider
                );
                Assert.Equal("nyc3", state["region"]);
                state["ipv4Address"] = "198.51.100.1";
                state["ipv4AddressPrivate"] = "10.0.0.1";
                state["ipv6Address"] = ipv6 ? "2001:db8::1" : "";
            }
            return Task.FromResult<(string?, object)>(($"{args.Name}-id", state));
        }

        public Task<object> CallAsync(MockCallArgs args) => throw new NotSupportedException();
    }
}
