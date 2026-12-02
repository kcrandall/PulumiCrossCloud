using Pulumi;
using Pulumi.DockerBuild;
using Pulumi.DockerBuild.Inputs;

namespace PulumiCrossCloud.Core;

public interface IContainerRegistry : ICloudResource, IPolicyProvider<ContainerRegistryPermissions>
{
    /// <summary>
    /// THe underlying resource representing the container registry.
    /// </summary>
    Resource Resource { get; }

    /// <summary>
    /// Gets the registry URL as an Output for Pulumi deployments.
    /// </summary>
    Output<string> RegistryUrlOutput { get; }

    /// <summary>Whether RegistryUrlOutput identifies the complete image repository, including its name.</summary>
    bool IsRepositoryScoped => false;

    /// <summary>Resolves the repository used by image builds and workload deployments.</summary>
    Output<string> GetImageRepository(string? imageName, bool? appendImageName = null)
    {
        var append = appendImageName ?? !IsRepositoryScoped;
        if (append)
            ArgumentException.ThrowIfNullOrWhiteSpace(imageName);

        return RegistryUrlOutput.Apply(url =>
        {
            var repository = url.TrimEnd('/');
            if (!append)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(repository);
                return repository;
            }
            return string.IsNullOrEmpty(repository) ? imageName! : $"{repository}/{imageName}";
        });
    }

    /// <summary>
    /// Gets registry configuration for DockerBuild with provider-specific authentication
    /// </summary>
    InputList<RegistryArgs> GetDockerBuildRegistryConfig();
}
