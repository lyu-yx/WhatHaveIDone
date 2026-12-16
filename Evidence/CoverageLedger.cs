using System.Linq;
namespace WhatHaveIDone;
internal static class CoverageLedger
{
    internal static void Record(MemoryDocument m,PreparedMemoryEvolution p)
    {
        m.Work.LastSelection=p.ProcessedItems.SelectMany(i=>i.DeltaMessages)
            .Select(x=>x.EvidenceId).OfType<string>().Distinct().ToList();
        // Only accepted, evidence-linked notes mark IDs as committed.
    }
}
