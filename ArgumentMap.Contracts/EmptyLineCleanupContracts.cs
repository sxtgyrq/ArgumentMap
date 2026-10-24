namespace ArgumentMap.Contracts;

public sealed record EmptyLineCleanupResult(string[] DeletedCodes, MapAreaSnapshot Map);
public interface IEmptyLineCleanupClient
{
    Task<ServiceResult<EmptyLineCleanupResult>> CleanEmptyLinesAsync();
}
