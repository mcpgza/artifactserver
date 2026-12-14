namespace ArtifactServer.Application.Common;

/// <summary>Builds absolute public URLs; implemented by the web host, which knows its own address.</summary>
public interface IPublicUrlProvider
{
    string FillUrl(string slug);
    string AdminFormUrl(Guid formId);
}
