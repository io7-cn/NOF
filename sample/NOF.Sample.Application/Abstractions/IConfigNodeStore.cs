using NOF.Application;

namespace NOF.Sample.Application;

/// <summary>Writes configuration nodes and saves changes staged in the shared persistence session.</summary>
public interface IConfigNodeStore : IConfigNodeRepository, IPersistenceSession
{
}
