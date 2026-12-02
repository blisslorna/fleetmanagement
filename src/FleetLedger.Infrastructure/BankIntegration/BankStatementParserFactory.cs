using System;
using FleetLedger.Application.DTOs;
using FleetLedger.Application.Interfaces;
using FleetLedger.Infrastructure.BankIntegration.Parsers;

namespace FleetLedger.Infrastructure.BankIntegration;

public class BankStatementParserFactory(ProfileDrivenCsvParser csvParser)
{
    public IBankStatementParser GetParserForProfile(string _ = "")
    {
        return csvParser;
    }
}
