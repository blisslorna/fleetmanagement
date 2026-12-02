using System.IO;
using System.Threading.Tasks;
using FleetLedger.Application.DTOs;

namespace FleetLedger.Application.Interfaces;

public interface IBankTransactionSource
{
    string SourceName { get; }
    Task<BankImportBatchResultDto> ImportTransactionsAsync(Stream stream, string fileName, string bankName, string importedBy = "Owner");
}
