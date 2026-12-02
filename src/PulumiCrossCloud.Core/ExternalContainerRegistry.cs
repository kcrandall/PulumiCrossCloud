using Pulumi;
using Pulumi.DockerBuild.Inputs;

namespace PulumiCrossCloud.Core;

/// <summary>References an existing registry for pulling public container images.</summary>
public sealed class ExternalContainerRegistry : ComponentResource, IContainerRegistry
{
    /// <param name="name">Logical Pulumi name of this reference.</param>
    /// <param name="registryUrl">Registry hostname with optional path, such as docker.io/library.</param>
    public ExternalContainerRegistry(string name, string registryUrl)
        : base("crosscloud:core:ExternalContainerRegistry", name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registryUrl);
        Name = name;
        RegistryUrlOutput = Output.Create(registryUrl.TrimEnd('/'));
        RegisterOutputs(new Dictionary<string, object?> { ["registryUrl"] = RegistryUrlOutput });
    }

    public string Name { get; }
    public CloudProvider Provider => CloudProvider.Other;
    public Output<string> Arn => RegistryUrlOutput;
    public Resource Resource => this;
    public Output<string> RegistryUrlOutput { get; }

    public InputList<RegistryArgs> GetDockerBuildRegistryConfig() => [];

    public IEnumerable<IPolicyStatement> GetPolicy(
        params ContainerRegistryPermissions[] permissions
    )
    {
        if (permissions.Any(permission => permission != ContainerRegistryPermissions.Pull))
            throw new NotSupportedException(
                "An external public registry reference supports anonymous pulls only."
            );

        return [];
    }
}
