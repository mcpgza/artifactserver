namespace ArtifactServer.Application.Common;

/// <summary>Builds absolute public URLs; implemented by the web host, which knows its own address.</summary>
public interface IPublicUrlProvider
{
    string FillUrl(string slug);
    string AdminFormUrl(Guid formId);
    /// <summary>The human's secret chat link (/c/{token}).</summary>
    string ChatUrl(string token);
    string AdminChatUrl(Guid chatId);
}
