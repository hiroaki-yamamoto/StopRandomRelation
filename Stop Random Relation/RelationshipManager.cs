using System.Runtime.CompilerServices;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Stop_Random_Relation;

/// <summary>
/// Core domain service coordinating relationship queries, thread-safe relation
/// severing, and <c>WorldPawnGC</c> protection checks for RimWorld pawns.
/// </summary>
public static class RelationshipManager
{
  private readonly struct RimWorldRelationAccessor : IRelationAccessor<Pawn, PawnRelationDef>
  {
    public object? GetSyncRoot(Pawn? pawn) => pawn?.relations;

    public PawnRoleInfo GetRoleInfo(Pawn? pawn) => PawnStateEvaluator.GetRoleInfo(pawn);

    public RelationCategory GetRelationCategory(PawnRelationDef? def) =>
      PawnStateEvaluator.GetRelationCategory(def);

    public bool HasAnyDirectRelations(Pawn pawn)
    {
      Pawn_RelationsTracker? relations = pawn.relations;
      if (relations == null)
      {
        return false;
      }

      lock (relations)
      {
        if (relations.DirectRelations != null && relations.DirectRelations.Count > 0)
        {
          return true;
        }

        if (relations.VirtualRelations != null && relations.VirtualRelations.Count > 0)
        {
          return true;
        }

        // Non-reflexive relations (e.g., Parent/ParentBirth) are stored only on
        // the child's DirectRelations, while the parent holds incoming links here.
        HashSet<Pawn>? incoming = GetIncomingRelationPawnsRef(relations);
        return incoming != null && incoming.Count > 0;
      }
    }

    public void SnapshotDirectRelations(
      Pawn pawn,
      List<DirectRelationEntry<Pawn, PawnRelationDef>> buffer)
    {
      Pawn_RelationsTracker? relations = pawn.relations;
      if (relations == null)
      {
        return;
      }

      List<Pawn> incomingPawns = ThreadLocalListCache<Pawn>.Rent();
      try
      {
        // Phase 1: Snapshot outgoing relations and incoming peer references under
        // subject's lock, then release before locking peers to prevent deadlocks.
        lock (relations)
        {
          List<DirectPawnRelation>? directRelations = relations.DirectRelations;
          if (directRelations != null && directRelations.Count > 0)
          {
            for (int i = 0; i < directRelations.Count; i++)
            {
              DirectPawnRelation rel = directRelations[i];
              if (rel != null && rel.def != null && rel.otherPawn != null)
              {
                buffer.Add(new DirectRelationEntry<Pawn, PawnRelationDef>(rel.def, rel.otherPawn));
              }
            }
          }

          HashSet<Pawn>? incoming = GetIncomingRelationPawnsRef(relations);
          if (incoming != null && incoming.Count > 0)
          {
            foreach (Pawn other in incoming)
            {
              if (other != null && other != pawn)
              {
                incomingPawns.Add(other);
              }
            }
          }
        }

        // Phase 2: Inspect each distinct peer's DirectRelations for links targeting subject.
        int outgoingCount = buffer.Count;
        for (int i = 0; i < incomingPawns.Count; i++)
        {
          Pawn other = incomingPawns[i];
          Pawn_RelationsTracker? otherRelations = other.relations;
          if (otherRelations == null)
          {
            continue;
          }

          int peerStart = buffer.Count;
          lock (otherRelations)
          {
            List<DirectPawnRelation>? otherDirect = otherRelations.DirectRelations;
            if (otherDirect == null || otherDirect.Count == 0)
            {
              continue;
            }

            for (int j = 0; j < otherDirect.Count; j++)
            {
              DirectPawnRelation rel = otherDirect[j];
              if (rel != null
                && rel.def != null
                && rel.otherPawn == pawn
                && !ContainsInRange(buffer, 0, outgoingCount, rel.def, other)
                && !ContainsInRange(buffer, peerStart, buffer.Count, rel.def, other))
              {
                buffer.Add(new DirectRelationEntry<Pawn, PawnRelationDef>(rel.def, other));
              }
            }
          }
        }
      }
      finally
      {
        ThreadLocalListCache<Pawn>.Return(incomingPawns);
      }
    }

    public bool RemoveDirectRelation(Pawn pawn, PawnRelationDef def, Pawn other)
    {
      if (pawn?.relations == null || def == null || other == null)
      {
        return false;
      }

      return pawn.relations.TryRemoveDirectRelation(def, other);
    }

    public void SnapshotVirtualRelations(
      Pawn pawn,
      List<VirtualRelationEntry<PawnRelationDef>> buffer)
    {
      Pawn_RelationsTracker? relations = pawn.relations;
      if (relations == null)
      {
        return;
      }

      lock (relations)
      {
        List<VirtualPawnRelation>? virtualRelations = relations.VirtualRelations;
        if (virtualRelations == null || virtualRelations.Count == 0)
        {
          return;
        }

        for (int i = 0; i < virtualRelations.Count; i++)
        {
          VirtualPawnRelation vrel = virtualRelations[i];
          if (vrel != null
            && vrel.def != null
            && vrel.record != null
            && !ContainsVirtualInRange(buffer, vrel.def, vrel.record))
          {
            buffer.Add(new VirtualRelationEntry<PawnRelationDef>(vrel.def, vrel.record));
          }
        }
      }
    }

    public void SnapshotVirtualRelationPeers(
      object record,
      Pawn subject,
      List<Pawn> peersBuffer)
    {
      if (record is not RelationshipRecord relRecord)
      {
        return;
      }

      lock (relRecord)
      {
        IReadOnlyCollection<Pawn>? references = relRecord.References;
        if (references == null || references.Count == 0)
        {
          return;
        }

        foreach (Pawn other in references)
        {
          if (other != null && !ReferenceEquals(other, subject))
          {
            peersBuffer.Add(other);
          }
        }
      }
    }

    public bool RemoveVirtualRelation(Pawn pawn, PawnRelationDef def, object record)
    {
      Pawn_RelationsTracker? relations = pawn?.relations;
      if (relations == null || def == null || record is not RelationshipRecord relRecord)
      {
        return false;
      }

      List<VirtualPawnRelation>? virtualRelations = relations.VirtualRelations;
      if (virtualRelations == null || virtualRelations.Count == 0)
      {
        return false;
      }

      bool removed = false;
      bool stillReferencesRecord = false;
      for (int i = virtualRelations.Count - 1; i >= 0; i--)
      {
        VirtualPawnRelation vrel = virtualRelations[i];
        if (vrel == null)
        {
          continue;
        }

        if (ReferenceEquals(vrel.def, def) && ReferenceEquals(vrel.record, relRecord))
        {
          virtualRelations.RemoveAt(i);
          removed = true;
        }
        else if (ReferenceEquals(vrel.record, relRecord))
        {
          stillReferencesRecord = true;
        }
      }

      if (removed && !stillReferencesRecord)
      {
        relRecord.RemoveReference(pawn);
      }

      return removed;
    }

    public void CleanupUnusedVirtualRecords()
    {
      RelationshipRecords? records = Find.RelationshipRecords;
      if (records == null)
      {
        return;
      }

      lock (records)
      {
        records.CleanupUnusedRecords();
      }
    }

    public string DescribePawn(Pawn? pawn) => PawnStateEvaluator.DescribePawn(pawn);

    public string DescribeRelation(PawnRelationDef? def)
    {
      return def == null ? "<null>" : def.defName;
    }

    private static bool ContainsVirtualInRange(
      List<VirtualRelationEntry<PawnRelationDef>> buffer,
      PawnRelationDef def,
      RelationshipRecord record)
    {
      for (int i = 0; i < buffer.Count; i++)
      {
        VirtualRelationEntry<PawnRelationDef> existing = buffer[i];
        if (ReferenceEquals(existing.Def, def) && ReferenceEquals(existing.Record, record))
        {
          return true;
        }
      }

      return false;
    }

    private static bool ContainsInRange(
      List<DirectRelationEntry<Pawn, PawnRelationDef>> buffer,
      int startIndex,
      int endExclusive,
      PawnRelationDef def,
      Pawn other)
    {
      for (int i = startIndex; i < endExclusive; i++)
      {
        DirectRelationEntry<Pawn, PawnRelationDef> existing = buffer[i];
        if (ReferenceEquals(existing.Def, def) && ReferenceEquals(existing.Other, other))
        {
          return true;
        }
      }

      return false;
    }
  }

  [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "pawnsWithDirectRelationsWithMe")]
  private static extern ref HashSet<Pawn>? GetIncomingRelationPawnsRef(
    Pawn_RelationsTracker relations);

  private readonly struct RimWorldWorldPawnPruneAccessor : IWorldPawnPruneAccessor<Pawn>
  {
    private readonly WorldPawns _worldPawns;
    private readonly bool _protectLivingFactionLeaders;

    public RimWorldWorldPawnPruneAccessor(
      WorldPawns worldPawns,
      bool protectLivingFactionLeaders)
    {
      _worldPawns = worldPawns;
      _protectLivingFactionLeaders = protectLivingFactionLeaders;
    }

    public WorldPawnPruneInfo GetWorldPawnPruneInfo(Pawn? pawn) =>
      PawnStateEvaluator.GetWorldPawnPruneInfo(pawn, _worldPawns, _protectLivingFactionLeaders);

    public bool TryDiscardWorldPawn(Pawn pawn)
    {
      if (pawn == null
        || pawn.Discarded
        || !_worldPawns.Contains(pawn)
        || _worldPawns.IsBeingDiscarded(pawn))
      {
        return false;
      }

      _worldPawns.RemoveAndDiscardPawnViaGC(pawn);
      return true;
    }

    public string DescribePawn(Pawn? pawn) => PawnStateEvaluator.DescribePawn(pawn);
  }

  private static readonly Action<string> VerboseLogger =
    msg => Log.Message($"[Stop Random Relation] {msg}");

  private static readonly object WorldPawnMaintenanceLock = new();

  /// <summary>
  /// Severs all direct relations on <paramref name="pawn"/> matching
  /// <paramref name="predicate"/>, clearing reciprocal references atomically.
  /// </summary>
  /// <param name="pawn">The target pawn whose relations are evaluated.</param>
  /// <param name="predicate">Filter specifying which relation definitions qualify for removal.</param>
  /// <returns>The number of relationships severed.</returns>
  /// <example>
  /// <code>
  /// int severed = RelationshipManager.SeverRelations(
  ///   leavingRaider,
  ///   relDef => relDef.familyByBloodRelation);
  /// </code>
  /// </example>
  public static int SeverRelations(Pawn? pawn, Func<PawnRelationDef, bool> predicate)
  {
    if (pawn == null || predicate == null)
    {
      return 0;
    }

    return RelationCleanupEngine.SeverRelations<Pawn, PawnRelationDef, RimWorldRelationAccessor>(
      default,
      pawn,
      predicate);
  }

  /// <summary>
  /// Determines whether a world pawn should be strictly protected from
  /// <c>WorldPawnGC</c>.
  /// </summary>
  /// <param name="pawn">The world pawn evaluated by GC.</param>
  /// <param name="protectFactionLeaders">Whether living faction leaders are protected.</param>
  /// <returns><c>true</c> if GC must retain this pawn; otherwise <c>false</c>.</returns>
  public static bool ShouldProtectFromGC(Pawn? pawn, bool protectFactionLeaders)
  {
    return protectFactionLeaders && PawnStateEvaluator.IsActiveFactionLeader(pawn);
  }

  /// <summary>
  /// Determines whether a world pawn should be strictly protected from
  /// <c>WorldPawnGC</c> under the provided <paramref name="options"/>.
  /// </summary>
  /// <param name="pawn">The world pawn evaluated by GC.</param>
  /// <param name="options">Current mod configuration snapshot.</param>
  /// <returns><c>true</c> if GC must retain this pawn; otherwise <c>false</c>.</returns>
  public static bool ShouldProtectFromGC(Pawn? pawn, in RelationCleanupOptions options)
  {
    if (!options.ModEnabled || !options.ProtectLivingFactionLeaders)
    {
      return false;
    }

    return PawnStateEvaluator.IsActiveFactionLeader(pawn);
  }

  /// <summary>
  /// Handles relationship cleanup when a pawn exits a map via <c>Pawn.ExitMap</c>.
  /// </summary>
  /// <param name="pawn">The pawn that exited the map.</param>
  /// <param name="options">Current mod configuration snapshot.</param>
  /// <returns>The number of relationships severed.</returns>
  public static int HandlePawnExitMap(Pawn? pawn, in RelationCleanupOptions options)
  {
    return RelationCleanupEngine.CleanForTrigger<Pawn, PawnRelationDef, RimWorldRelationAccessor>(
      default,
      pawn,
      RelationTrigger.MapExit,
      options,
      options.VerboseLogging ? VerboseLogger : null);
  }

  /// <summary>
  /// Handles relationship cleanup when a pawn dies via <c>Pawn.Kill</c>.
  /// </summary>
  /// <param name="pawn">The pawn that died.</param>
  /// <param name="options">Current mod configuration snapshot.</param>
  /// <returns>The number of relationships severed.</returns>
  public static int HandlePawnKilled(Pawn? pawn, in RelationCleanupOptions options)
  {
    return RelationCleanupEngine.CleanForTrigger<Pawn, PawnRelationDef, RimWorldRelationAccessor>(
      default,
      pawn,
      RelationTrigger.Death,
      options,
      options.VerboseLogging ? VerboseLogger : null);
  }

  /// <summary>
  /// Handles relationship cleanup when a deceased pawn's corpse becomes
  /// permanently unresurrectable (destroyed, cremated, butchered, or desiccated).
  /// </summary>
  /// <param name="pawn">The deceased pawn whose corpse is no longer resurrectable.</param>
  /// <param name="options">Current mod configuration snapshot.</param>
  /// <returns>The number of relationships severed.</returns>
  public static int HandlePermanentDeath(Pawn? pawn, in RelationCleanupOptions options)
  {
    return RelationCleanupEngine.CleanForTrigger<Pawn, PawnRelationDef, RimWorldRelationAccessor>(
      default,
      pawn,
      RelationTrigger.PermanentDeath,
      options,
      options.VerboseLogging ? VerboseLogger : null);
  }

  /// <summary>
  /// Scans current world pawns and severs relations between non-colonist
  /// world pawns neither of whom is present on a colonist map.
  /// </summary>
  /// <param name="options">Current mod configuration snapshot.</param>
  /// <returns>Total number of relationships severed across the sweep.</returns>
  public static int CleanAllOffMapWorldPawnRelations(in RelationCleanupOptions options)
  {
    if (!options.ModEnabled || !options.CleanOffMapWorldPawnRelations)
    {
      return 0;
    }

    lock (WorldPawnMaintenanceLock)
    {
      var worldPawns = Find.WorldPawns?.AllPawnsAliveOrDead;
      if (worldPawns == null || worldPawns.Count == 0)
      {
        return 0;
      }

      // Copy only world pawns that have direct or incoming relations so empty pawns are skipped in O(1).
      List<Pawn> candidates = ThreadLocalListCache<Pawn>.Rent();
      try
      {
        for (int i = 0; i < worldPawns.Count; i++)
        {
          Pawn? pawn = worldPawns[i];
          if (pawn != null && default(RimWorldRelationAccessor).HasAnyDirectRelations(pawn))
          {
            candidates.Add(pawn);
          }
        }

        if (candidates.Count == 0)
        {
          return 0;
        }

        return RelationCleanupEngine.CleanOffMapWorldPawns<Pawn, PawnRelationDef, RimWorldRelationAccessor>(
          default,
          candidates,
          options,
          options.VerboseLogging ? VerboseLogger : null);
      }
      finally
      {
        ThreadLocalListCache<Pawn>.Return(candidates);
      }
    }
  }

  /// <summary>
  /// Evaluates world pawns and deletes all unprotected, off-map candidates
  /// when their count reaches
  /// <see cref="RelationCleanupOptions.UnprotectedOffMapWorldPawnThreshold"/>,
  /// displaying an in-game message reporting the deleted count.
  /// </summary>
  /// <param name="options">Current mod configuration snapshot.</param>
  /// <param name="onDeleted">
  /// Optional callback overriding the default <see cref="Messages.Message(string, MessageTypeDef, bool)"/> notification.
  /// </param>
  /// <returns>The number of world pawns deleted.</returns>
  public static int PruneExcessUnprotectedOffMapWorldPawns(
    in RelationCleanupOptions options,
    Action<int>? onDeleted = null)
  {
    if (!options.ModEnabled || !options.DeleteUnprotectedOffMapWorldPawns)
    {
      return 0;
    }

    int deletedCount;
    lock (WorldPawnMaintenanceLock)
    {
      WorldPawns? worldPawns = Find.WorldPawns;
      List<Pawn>? allPawns = worldPawns?.AllPawnsAliveOrDead;
      if (worldPawns == null || allPawns == null || allPawns.Count == 0)
      {
        return 0;
      }

      int threshold = RelationCleanupOptions.ClampWorldPawnThreshold(
        options.UnprotectedOffMapWorldPawnThreshold);
      if (allPawns.Count < threshold)
      {
        return 0;
      }

      // Copy the reusable WorldPawns scratch list before evaluating/discarding pawns.
      List<Pawn> snapshot = ThreadLocalListCache<Pawn>.Rent();
      try
      {
        snapshot.AddRange(allPawns);
        deletedCount = RelationCleanupEngine.PruneUnprotectedOffMapWorldPawns(
          new RimWorldWorldPawnPruneAccessor(worldPawns, options.ProtectLivingFactionLeaders),
          snapshot,
          options,
          onDeleted: null,
          options.VerboseLogging ? VerboseLogger : null);
      }
      finally
      {
        ThreadLocalListCache<Pawn>.Return(snapshot);
      }
    }

    if (deletedCount > 0)
    {
      (onDeleted ?? NotifyWorldPawnsDeleted)(deletedCount);
    }

    return deletedCount;
  }

  private static void NotifyWorldPawnsDeleted(int deletedCount)
  {
    if (deletedCount <= 0 || Current.ProgramState != ProgramState.Playing)
    {
      return;
    }

    Messages.Message(
      "SRR_WorldPawnsDeletedMessage".Translate(deletedCount),
      MessageTypeDefOf.NeutralEvent,
      historical: true);
  }
}
