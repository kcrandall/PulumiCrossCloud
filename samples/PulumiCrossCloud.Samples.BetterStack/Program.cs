using Pulumi;
using Pulumi.BetterStack;
using PulumiCrossCloud.BetterStack;

return await Deployment.RunAsync(() =>
{
    var config = new Pulumi.Config();
    var name = config.Require("hostname");
    var machine = new BetterStackCloudResourceFactory().CreateMachine(
        name,
        new ServerArgs
        {
            Name = name,
            TeamId = config.Require("teamId"),
            Image = config.Require("image"),
            ServerType = config.Require("serverType"),
            SshKeys = { config.Require("sshKeySlug") },
        }
    );
    return new Dictionary<string, object?>
    {
        ["serverId"] = machine.Arn,
        ["publicAddresses"] = machine.PublicAddresses,
    };
});
