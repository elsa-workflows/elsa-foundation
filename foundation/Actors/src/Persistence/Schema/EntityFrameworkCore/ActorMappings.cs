using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.Actors.Persistence.Schema.EntityFrameworkCore;

/// <summary>The rows for owning actors, delivering their messages and committing their turns.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public static class ActorMappings
{
    /// <summary>Registers byte length for each provider to translate.</summary>
    public static DbFunctionBuilder MapByteCount(ModelBuilder modelBuilder) => modelBuilder.HasDbFunction(() => ByteCount(""));

    /// <summary>In a query, how many bytes <paramref name="text"/> takes in UTF-8.</summary>
    public static int ByteCount(string text) => throw new NotSupportedException("Only a query can count the bytes of a stored text.");

    /// <summary>Whether a JSON document contains another one.</summary>
    internal static bool JsonContains(string document, string part) => throw new NotSupportedException("Only a query can call this.");

    public static void MapJsonContains(ModelBuilder modelBuilder) =>
        modelBuilder.HasDbFunction(() => JsonContains("", "")).HasName("json_contains").IsBuiltIn();

    public static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new PartitionConfiguration());
        modelBuilder.ApplyConfiguration(new NodeConfiguration());
        modelBuilder.ApplyConfiguration(new InstanceConfiguration());
        modelBuilder.ApplyConfiguration(new MessageConfiguration());
        modelBuilder.ApplyConfiguration(new SubscriptionConfiguration());
        modelBuilder.ApplyConfiguration(new JournalEntryConfiguration());
        modelBuilder.ApplyConfiguration(new ActorListItemConfiguration());

        modelBuilder.ApplyConfiguration(new ReferenceIssuerConfiguration());
        modelBuilder.ApplyConfiguration(new RootBirthConfiguration());
        modelBuilder.ApplyConfiguration(new StartReceiptConfiguration());
        modelBuilder.ApplyConfiguration(new ExclusiveStartConfiguration());
        modelBuilder.ApplyConfiguration(new DirectReceiptConfiguration());
        modelBuilder.ApplyConfiguration(new ChildCascadeConfiguration());

        modelBuilder.ApplyConfiguration(new WorkerAssignmentConfiguration());
        modelBuilder.ApplyConfiguration(new OperatorReceiptConfiguration());
        modelBuilder.ApplyConfiguration(new ParkSkippedEventConfiguration());
        modelBuilder.ApplyConfiguration(new RetentionPolicyConfiguration());
    }

    public static void NumberMessages(ModelBuilder modelBuilder, string strategyAnnotation, string columnType) =>
        modelBuilder.Entity<MessageEntity>().Property(x => x.Seq).HasColumnType(columnType).Metadata.RemoveAnnotation(strategyAnnotation);

    public static void AddNodeSignals(ModelBuilder modelBuilder, string numberType) => modelBuilder.Entity<NodeSignalEntity>(b =>
    {
        b.ToTable("elsa_engine_node_signal");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnType(numberType);
        b.HasIndex(x => new { x.Node, x.Id }, "IX_elsa_engine_node_signal_Node");
    });


    private static void CheckTenants(ModelBuilder modelBuilder, string sql)
    {
        modelBuilder.Entity<RootBirthEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_root_Tenant", sql));
        modelBuilder.Entity<RetentionPolicyEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_retention_policy_Tenant", sql));
    }

    /// <summary>Gives the JSON that the database reads into a type of its own, which has no order.</summary>
    public static void MapDocuments(ModelBuilder modelBuilder, string columnType)
    {
        PropertyBuilder[] documents = [modelBuilder.Entity<ActorListItemEntity>().Property(x => x.Type),
            modelBuilder.Entity<ActorListItemEntity>().Property(x => x.Labels), modelBuilder.Entity<ChildCascadeEntity>().Property(x => x.Children),
            modelBuilder.Entity<ChildCascadeEntity>().Property(x => x.Jobs)];
        foreach (var document in documents)
        {
            document.HasColumnType(columnType).Metadata.SetCollation(null);
            // EfOrdinalCollation tells MySQL's provider the collation a second time.
            document.Metadata.RemoveAnnotation("MySQL:Collation");
        }
    }

    /// <summary>The index that finds the operator commands of a workflow.</summary>
    /// <param name="includeAnnotation">What this database's provider calls the columns that an index only carries along, or null when
    /// the database has none. They then join the key.</param>
    public static void IndexOperatorCommands(ModelBuilder modelBuilder, string? includeAnnotation = null) => modelBuilder.Entity<MessageEntity>(b =>
    {
        const string name = "IX_elsa_engine_message_Pending";
        string[] key = [nameof(MessageEntity.Partition), nameof(MessageEntity.Target), nameof(MessageEntity.Seq)];
        var index = includeAnnotation is null
            ? b.HasIndex([.. key, nameof(MessageEntity.Due)], name)
            : b.HasIndex(key, name).HasAnnotation(includeAnnotation, new[] { nameof(MessageEntity.Due) });
        index.HasFilter("\"InboxScope\" = -4 AND \"Id\" >= 'operator/' AND \"Id\" < 'operator0' AND NOT \"Done\"");
    });


    public static void PostgreSql(ModelBuilder modelBuilder)
    {
        CheckTenants(modelBuilder, "length(\"Tenant\") BETWEEN 1 AND 64 AND \"Tenant\" !~ '[^a-z0-9-]'");
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Children", """
            "Cursor" < jsonb_array_length("Children") + coalesce(jsonb_array_length("Jobs"->'Entries'), 0)
            """));
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Jobs", """
            "Jobs" IS NULL OR coalesce(jsonb_array_length("Jobs"->'Entries') > 0, false)
            """));

        modelBuilder.Entity<MessageEntity>().HasIndex(x => new { x.Partition, x.Seq }, "IX_elsa_engine_message_Partition_Seq");
        IndexOperatorCommands(modelBuilder, "Npgsql:IndexInclude");
    }

    public static void Sqlite(ModelBuilder modelBuilder)
    {
        CheckTenants(modelBuilder, "length(\"Tenant\") BETWEEN 1 AND 64 AND instr(\"Tenant\", char(0)) = 0 AND \"Tenant\" NOT GLOB '*[^a-z0-9-]*'");
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Children", """
            json_valid("Children") AND json_type("Children") = 'array' AND
            "Cursor" < json_array_length("Children") + coalesce(json_array_length("Jobs", '$.Entries'), 0)
            """));
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Jobs", """
            "Jobs" IS NULL OR json_valid("Jobs") AND coalesce(json_array_length("Jobs", '$.Entries') > 0, false)
            """));

        modelBuilder.Entity<MessageEntity>(b =>
        {
            // One writer at a time: the store assigns the next number under the write lock.
            b.Property(x => x.Seq).ValueGeneratedNever();
            b.HasIndex(x => x.Seq, "IX_elsa_engine_message_Seq").IsUnique();
        });
        IndexOperatorCommands(modelBuilder);
    }

    public static void MySqlIndexes(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<NameLockEntity>(b =>
        {
            b.ToTable("elsa_engine_name_lock");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
        });
        modelBuilder.Entity<MessageEntity>(b =>
        {
            // MySQL numbers a column only when the table is created with a key on it.
            b.HasAlternateKey(x => x.Seq);
            b.HasIndex(x => new { x.Partition, x.Seq }, "IX_elsa_engine_message_Partition_Seq");

            // Other databases filter this index by a range of ids. Here only a column of its own keeps the other messages of a workflow out of the search.
            b.Property<bool>(IsCommand).HasComputedColumnSql("`InboxScope` = -4 AND `Id` >= 'operator/' AND `Id` < 'operator0'");
            b.HasIndex([IsCommand, nameof(MessageEntity.Done), nameof(MessageEntity.Partition), nameof(MessageEntity.Target), nameof(MessageEntity.Seq),
                nameof(MessageEntity.Due)], "IX_elsa_engine_message_Pending");
        });

    }

    public static void MySqlAssignments(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WorkerAssignmentEntity>().Property<bool>(HasPendingResult).HasComputedColumnSql("`PendingResult` IS NOT NULL");
        ReplaceIndex<WorkerAssignmentEntity>("PendingResult", HasPendingResult, nameof(WorkerAssignmentEntity.Partition), nameof(WorkerAssignmentEntity.Tenant),
            nameof(WorkerAssignmentEntity.Actor), nameof(WorkerAssignmentEntity.Creation), nameof(WorkerAssignmentEntity.Generation));
        ReplaceIndex<SubscriptionEntity>("CatchUp", nameof(SubscriptionEntity.CatchThrough));

        IndexBuilder ReplaceIndex<TRow>(string name, params string[] columns) where TRow : class
        {
            var table = modelBuilder.Entity<TRow>();
            name = $"IX_{table.Metadata.GetTableName()}_{name}";
            table.Metadata.RemoveIndex(table.Metadata.FindIndex(name)!);
            return table.HasIndex(columns, name);
        }
    }

    public static void MySqlTenants(ModelBuilder modelBuilder)
    {
        CheckTenants(modelBuilder, "char_length(`Tenant`) BETWEEN 1 AND 64 AND NOT regexp_like(`Tenant`, '[^a-z0-9-]', 'c')");
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Children",
            "json_type(`Children`) = 'ARRAY' AND `Cursor` < json_length(`Children`) + coalesce(json_length(`Jobs`, '$.Entries'), 0)"));
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Jobs",
            "`Jobs` IS NULL OR coalesce(json_type(json_extract(`Jobs`, '$.Entries')) = 'ARRAY' AND json_length(`Jobs`, '$.Entries') > 0, false)"));
    }

    private const string IsCommand = "IsCommand", HasPendingResult = "HasPendingResult";
    public static void SqlServerIndexes(ModelBuilder modelBuilder)
    {
        Order<MessageEntity>(nameof(MessageEntity.Seq)).IsUnique();
        Order<SubscriptionEntity>(nameof(SubscriptionEntity.Actor));
        Order<ParkSkippedEventEntity>(nameof(ParkSkippedEventEntity.Reference));
        IndexBuilder Order<TRow>(params string[] columns) where TRow : class
        {
            var table = modelBuilder.Entity<TRow>();
            return table.HasIndex(columns, $"IX_{table.Metadata.GetTableName()}_{string.Join('_', columns)}").HasAnnotation(Clustered, true);
        }
    }

    public static void SqlServerTenants(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MessageEntity>().HasIndex(x => new { x.Partition, x.Seq }, "IX_elsa_engine_message_Partition_Seq");

        CheckTenants(modelBuilder, "DATALENGTH([Tenant]) BETWEEN 2 AND 128 AND [Tenant] NOT LIKE '%[^a-z0-9-]%'");
        // A constraint can't count the entries of a JSON array here, so the store alone keeps the cursor within them.
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Children",
            "ISJSON([Children]) = 1 AND [Children] LIKE '[[]%'"));
        modelBuilder.Entity<ChildCascadeEntity>().ToTable(t => t.HasCheckConstraint("CK_elsa_engine_child_cascade_Jobs",
            "[Jobs] IS NULL OR ISJSON([Jobs]) = 1 AND JSON_QUERY([Jobs], '$.Entries[0]') IS NOT NULL"));
    }

    private const string Clustered = "SqlServer:Clustered";
}
