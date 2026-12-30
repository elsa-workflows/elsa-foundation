using System.ComponentModel.DataAnnotations;

namespace Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;

/// <summary>The format of the stored messages, state and journal.</summary>
internal sealed class StoreVersionEntity
{
    public int Id { get; set; }
    public int StoreSchema { get; set; }
    public int MessageProtocol { get; set; }
    public int JournalCodec { get; set; }
}
