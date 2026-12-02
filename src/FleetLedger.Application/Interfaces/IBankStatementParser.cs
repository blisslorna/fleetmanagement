using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;

namespace FleetLedger.Application.Interfaces;

public interface IBankStatementParser
{
    Task<ParsedStatementResultDto> ParseAsync(Stream stream, string fileName, BankFormatProfile? profile = null, CancellationToken cancellationToken = default);
}
