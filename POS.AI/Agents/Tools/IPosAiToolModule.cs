using System.Collections.Generic;
using Microsoft.Extensions.AI;
using POS.AI.Models;

namespace POS.AI.Agents.Tools;

/// <summary>
/// Extensible plug-in contract for all POS.AI tool modules.
/// Any new domain module added in the future (e.g., Suppliers, Hardware Terminals, Payroll, Custom ML Models)
/// simply implements IPosAiToolModule and is automatically discovered by the Copilot Orchestrator.
/// </summary>
public interface IPosAiToolModule
{
    string ModuleKey { get; }
    string ModuleName { get; }
    IReadOnlyList<AiToolCapabilityDto> GetCapabilities();
    IReadOnlyList<AIFunction> GetAiFunctions();
}
