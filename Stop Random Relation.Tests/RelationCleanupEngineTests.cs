using Xunit;

namespace Stop_Random_Relation.Tests;

public class RelationCleanupEngineTests
{
  private sealed class FakeRelationDef
  {
    public string Name { get; }
    public RelationCategory Category { get; }

    public FakeRelationDef(string name, RelationCategory category)
    {
      Name = name;
      Category = category;
    }
  }

  private sealed class FakeRelationshipRecord
  {
    public string Name { get; }
    public HashSet<FakePawn> References { get; } = [];

    public FakeRelationshipRecord(string name)
    {
      Name = name;
    }

    public void AddReference(FakePawn pawn)
    {
      lock (this)
      {
        References.Add(pawn);
      }
    }

    public void RemoveReference(FakePawn pawn)
    {
      lock (this)
      {
        References.Remove(pawn);
      }
    }
  }

  private sealed class FakeRelationshipRecordStore
  {
    public List<FakeRelationshipRecord> Records { get; } = [];

    public FakeRelationshipRecord Create(string name)
    {
      var rec = new FakeRelationshipRecord(name);
      lock (this)
      {
        Records.Add(rec);
      }
      return rec;
    }

    public void CleanupUnusedRecords()
    {
      lock (this)
      {
        for (int i = Records.Count - 1; i >= 0; i--)
        {
          FakeRelationshipRecord rec = Records[i];
          List<FakePawn> refs;
          lock (rec)
          {
            if (rec.References.Count > 1)
            {
              continue;
            }
            refs = rec.References.ToList();
          }

          foreach (FakePawn pawn in refs)
          {
            lock (pawn.SyncRoot)
            {
              pawn.VirtualRelations.RemoveAll(v => ReferenceEquals(v.Record, rec));
            }
          }

          Records.RemoveAt(i);
        }
      }
    }
  }

  private sealed class FakePawn
  {
    public string Id { get; }
    public PawnRoleInfo Role { get; set; }
    public object SyncRoot { get; } = new();
    public List<(FakeRelationDef Def, FakePawn Other)> Relations { get; } = [];
    public List<(FakeRelationDef Def, FakeRelationshipRecord Record)> VirtualRelations { get; } = [];
    public HashSet<FakePawn> IncomingPeers { get; } = [];

    public FakePawn(string id, PawnRoleInfo role)
    {
      Id = id;
      Role = role;
    }

    public void AddMutualRelation(FakeRelationDef def, FakePawn other)
    {
      lock (SyncRoot)
      {
        Relations.Add((def, other));
        IncomingPeers.Add(other);
      }
      lock (other.SyncRoot)
      {
        other.Relations.Add((def, this));
        other.IncomingPeers.Add(this);
      }
    }

    /// <summary>
    /// Models non-reflexive RimWorld relations (such as Parent / ParentBirth)
    /// where only the child stores the direct relation and the parent only
    /// tracks the child in <c>pawnsWithDirectRelationsWithMe</c>.
    /// </summary>
    public void AddDirectedRelation(FakeRelationDef def, FakePawn other)
    {
      lock (SyncRoot)
      {
        Relations.Add((def, other));
      }
      lock (other.SyncRoot)
      {
        other.IncomingPeers.Add(this);
      }
    }

    public void AddVirtualRelation(FakeRelationDef def, FakeRelationshipRecord record)
    {
      lock (SyncRoot)
      {
        VirtualRelations.Add((def, record));
      }
      record.AddReference(this);
    }

    public int RelationCount
    {
      get
      {
        lock (SyncRoot)
        {
          return Relations.Count;
        }
      }
    }

    public int VirtualRelationCount
    {
      get
      {
        lock (SyncRoot)
        {
          return VirtualRelations.Count;
        }
      }
    }

    public int IncomingPeerCount
    {
      get
      {
        lock (SyncRoot)
        {
          return IncomingPeers.Count;
        }
      }
    }
  }

  private readonly struct FakeRelationAccessor : IRelationAccessor<FakePawn, FakeRelationDef>
  {
    private readonly FakeRelationshipRecordStore? _recordStore;

    public FakeRelationAccessor(FakeRelationshipRecordStore? recordStore = null)
    {
      _recordStore = recordStore;
    }

    public object? GetSyncRoot(FakePawn? pawn) => pawn?.SyncRoot;

    public PawnRoleInfo GetRoleInfo(FakePawn? pawn) => pawn?.Role ?? default;

    public RelationCategory GetRelationCategory(FakeRelationDef? def) =>
      def?.Category ?? RelationCategory.None;

    public bool HasAnyDirectRelations(FakePawn pawn)
    {
      lock (pawn.SyncRoot)
      {
        return pawn.Relations.Count > 0
          || pawn.VirtualRelations.Count > 0
          || pawn.IncomingPeers.Count > 0;
      }
    }

    public void SnapshotDirectRelations(
      FakePawn pawn,
      List<DirectRelationEntry<FakePawn, FakeRelationDef>> buffer)
    {
      List<FakePawn> incoming;
      lock (pawn.SyncRoot)
      {
        foreach ((FakeRelationDef def, FakePawn other) in pawn.Relations)
        {
          buffer.Add(new DirectRelationEntry<FakePawn, FakeRelationDef>(def, other));
        }

        incoming = pawn.IncomingPeers.ToList();
      }

      foreach (FakePawn other in incoming)
      {
        lock (other.SyncRoot)
        {
          foreach ((FakeRelationDef def, FakePawn target) in other.Relations)
          {
            if (ReferenceEquals(target, pawn)
              && !buffer.Contains(new DirectRelationEntry<FakePawn, FakeRelationDef>(def, other)))
            {
              buffer.Add(new DirectRelationEntry<FakePawn, FakeRelationDef>(def, other));
            }
          }
        }
      }
    }

    public bool RemoveDirectRelation(FakePawn pawn, FakeRelationDef def, FakePawn other)
    {
      bool removed = false;
      for (int i = pawn.Relations.Count - 1; i >= 0; i--)
      {
        (FakeRelationDef d, FakePawn o) = pawn.Relations[i];
        if (ReferenceEquals(d, def) && ReferenceEquals(o, other))
        {
          pawn.Relations.RemoveAt(i);
          removed = true;
          break;
        }
      }

      if (removed && !pawn.Relations.Any(r => ReferenceEquals(r.Other, other)))
      {
        other.IncomingPeers.Remove(pawn);
      }

      return removed;
    }

    public void SnapshotVirtualRelations(
      FakePawn pawn,
      List<VirtualRelationEntry<FakeRelationDef>> buffer)
    {
      lock (pawn.SyncRoot)
      {
        foreach ((FakeRelationDef def, FakeRelationshipRecord rec) in pawn.VirtualRelations)
        {
          var entry = new VirtualRelationEntry<FakeRelationDef>(def, rec);
          if (!buffer.Contains(entry))
          {
            buffer.Add(entry);
          }
        }
      }
    }

    public void SnapshotVirtualRelationPeers(
      object record,
      FakePawn subject,
      List<FakePawn> peersBuffer)
    {
      if (record is not FakeRelationshipRecord rec)
      {
        return;
      }

      lock (rec)
      {
        foreach (FakePawn other in rec.References)
        {
          if (!ReferenceEquals(other, subject))
          {
            peersBuffer.Add(other);
          }
        }
      }
    }

    public bool RemoveVirtualRelation(FakePawn pawn, FakeRelationDef def, object record)
    {
      if (record is not FakeRelationshipRecord rec)
      {
        return false;
      }

      bool removed = false;
      bool stillReferencesRecord = false;
      for (int i = pawn.VirtualRelations.Count - 1; i >= 0; i--)
      {
        (FakeRelationDef d, FakeRelationshipRecord r) = pawn.VirtualRelations[i];
        if (ReferenceEquals(d, def) && ReferenceEquals(r, rec))
        {
          pawn.VirtualRelations.RemoveAt(i);
          removed = true;
        }
        else if (ReferenceEquals(r, rec))
        {
          stillReferencesRecord = true;
        }
      }

      if (removed && !stillReferencesRecord)
      {
        rec.RemoveReference(pawn);
      }

      return removed;
    }

    public void CleanupUnusedVirtualRecords()
    {
      _recordStore?.CleanupUnusedRecords();
    }

    public string DescribePawn(FakePawn? pawn) => pawn?.Id ?? "<null>";

    public string DescribeRelation(FakeRelationDef? def) => def?.Name ?? "<null>";
  }

  private static readonly FakeRelationDef BloodParent = new("Parent", RelationCategory.Blood);
  private static readonly FakeRelationDef BloodSibling = new("Sibling", RelationCategory.Blood);
  private static readonly FakeRelationDef MarriageSpouse = new("Spouse", RelationCategory.MarriageOrRomance);
  private static readonly FakeRelationDef AnimalBond = new("Bond", RelationCategory.None);

  private static readonly PawnRoleInfo ColonistRole = new(true, true, false, false, true, false);
  private static readonly PawnRoleInfo WorldOffMapRole = new(false, false, false, false, false, false);
  private static readonly PawnRoleInfo WorldOnMapRole = new(false, false, false, false, true, false);

  [Fact]
  public void SeverRelations_RemovesDirectedAndReciprocalRelations_PreservesUnmatched()
  {
    var raider = new FakePawn("Raider", WorldOffMapRole);
    var colonist = new FakePawn("Colonist", ColonistRole);
    var bondedAnimal = new FakePawn("Wolf", WorldOnMapRole);

    raider.AddMutualRelation(BloodSibling, colonist);
    raider.AddMutualRelation(AnimalBond, bondedAnimal);

    var logs = new List<string>();
    int severed = RelationCleanupEngine.SeverRelations<FakePawn, FakeRelationDef, FakeRelationAccessor>(
      default,
      raider,
      def => def.Category == RelationCategory.Blood,
      logs.Add);

    Assert.Equal(1, severed);
    Assert.Single(logs);
    Assert.Equal(0, colonist.RelationCount);
    Assert.Equal(1, raider.RelationCount);
    Assert.Equal(1, bondedAnimal.RelationCount);
  }

  [Fact]
  public void CleanForTrigger_TriadicRelations_PreservesRemainingColonistTree()
  {
    // Colonist A <-> Colonist B <-> Raider C (C exits map).
    var colonistA = new FakePawn("ColonistA", ColonistRole);
    var colonistB = new FakePawn("ColonistB", ColonistRole);
    var raiderC = new FakePawn("RaiderC", WorldOffMapRole);

    colonistA.AddMutualRelation(BloodSibling, colonistB);
    colonistB.AddMutualRelation(BloodSibling, raiderC);

    int severed = RelationCleanupEngine.CleanForTrigger<FakePawn, FakeRelationDef, FakeRelationAccessor>(
      default,
      raiderC,
      RelationTrigger.MapExit,
      RelationCleanupOptions.Default);

    Assert.Equal(1, severed);
    Assert.Equal(0, raiderC.RelationCount);
    Assert.Equal(1, colonistA.RelationCount);
    Assert.Equal(1, colonistB.RelationCount);
  }

  [Fact]
  public void CleanForTrigger_MarriageRelation_RespectsIncludeNonBloodToggle()
  {
    var raider = new FakePawn("Raider", WorldOffMapRole);
    var colonist = new FakePawn("Colonist", ColonistRole);
    raider.AddMutualRelation(MarriageSpouse, colonist);

    RelationCleanupOptions skipMarriage = RelationCleanupOptions.Default with
    {
      IncludeNonBloodRelations = false,
    };

    int severedWhenDisabled = RelationCleanupEngine.CleanForTrigger<FakePawn, FakeRelationDef, FakeRelationAccessor>(
      default,
      raider,
      RelationTrigger.MapExit,
      skipMarriage);

    Assert.Equal(0, severedWhenDisabled);
    Assert.Equal(1, raider.RelationCount);
    Assert.Equal(1, colonist.RelationCount);

    int severedWhenEnabled = RelationCleanupEngine.CleanForTrigger<FakePawn, FakeRelationDef, FakeRelationAccessor>(
      default,
      raider,
      RelationTrigger.MapExit,
      RelationCleanupOptions.Default);

    Assert.Equal(1, severedWhenEnabled);
    Assert.Equal(0, raider.RelationCount);
    Assert.Equal(0, colonist.RelationCount);
  }

  [Fact]
  public void CleanOffMapWorldPawns_SeversOffMapPairs_PreservesOnMapAndColonistTies()
  {
    var offMapA = new FakePawn("OffMapA", WorldOffMapRole);
    var offMapB = new FakePawn("OffMapB", WorldOffMapRole);
    var onMapVisitor = new FakePawn("Visitor", WorldOnMapRole);
    var colonist = new FakePawn("Colonist", ColonistRole);

    offMapA.AddMutualRelation(BloodSibling, offMapB);
    offMapA.AddMutualRelation(MarriageSpouse, colonist);
    onMapVisitor.AddMutualRelation(BloodSibling, offMapB);

    var logs = new List<string>();
    RelationCleanupOptions options = RelationCleanupOptions.Default with
    {
      VerboseLogging = true,
    };

    int severed = RelationCleanupEngine.CleanOffMapWorldPawns<FakePawn, FakeRelationDef, FakeRelationAccessor>(
      default,
      [offMapA, offMapB, onMapVisitor, colonist],
      options,
      logs.Add);

    // Only OffMapA <-> OffMapB should be severed.
    Assert.Equal(1, severed);
    Assert.Single(logs);
    Assert.Equal(1, offMapA.RelationCount); // Still tied to Colonist.
    Assert.Equal(1, colonist.RelationCount);
    Assert.Equal(1, onMapVisitor.RelationCount); // On colonist map -> kept.
    Assert.Equal(1, offMapB.RelationCount); // Still tied to on-map Visitor.
  }

  [Fact]
  public void CleanOffMapWorldPawns_CleansDeadUnresurrectableColonist_PreservesResurrectable()
  {
    var deadPermColonist = new FakePawn(
      "DeadPermColonist",
      new PawnRoleInfo(true, true, true, false, false, false));
    var deadResColonist = new FakePawn(
      "DeadResColonist",
      new PawnRoleInfo(true, true, true, true, true, false));
    var livingColonist = new FakePawn("LivingColonist", ColonistRole);

    deadPermColonist.AddMutualRelation(BloodSibling, livingColonist);
    deadResColonist.AddMutualRelation(BloodSibling, livingColonist);

    int severed = RelationCleanupEngine.CleanOffMapWorldPawns<FakePawn, FakeRelationDef, FakeRelationAccessor>(
      default,
      [deadPermColonist, deadResColonist, livingColonist],
      RelationCleanupOptions.Default);

    Assert.Equal(1, severed);
    Assert.Equal(0, deadPermColonist.RelationCount);
    Assert.Equal(1, deadResColonist.RelationCount);
    Assert.Equal(1, livingColonist.RelationCount);
  }

  private readonly struct CountingEmptySkipAccessor : IRelationAccessor<FakePawn, FakeRelationDef>
  {
    private readonly Action _onSnapshotOrRoleEvaluated;

    public CountingEmptySkipAccessor(Action onSnapshotOrRoleEvaluated)
    {
      _onSnapshotOrRoleEvaluated = onSnapshotOrRoleEvaluated;
    }

    public object? GetSyncRoot(FakePawn? pawn) => pawn?.SyncRoot;

    public PawnRoleInfo GetRoleInfo(FakePawn? pawn)
    {
      _onSnapshotOrRoleEvaluated();
      return pawn?.Role ?? default;
    }

    public RelationCategory GetRelationCategory(FakeRelationDef? def) =>
      def?.Category ?? RelationCategory.None;

    public bool HasAnyDirectRelations(FakePawn pawn)
    {
      lock (pawn.SyncRoot)
      {
        return pawn.Relations.Count > 0;
      }
    }

    public void SnapshotDirectRelations(
      FakePawn pawn,
      List<DirectRelationEntry<FakePawn, FakeRelationDef>> buffer)
    {
      _onSnapshotOrRoleEvaluated();
    }

    public bool RemoveDirectRelation(FakePawn pawn, FakeRelationDef def, FakePawn other) => false;
    public void SnapshotVirtualRelations(FakePawn pawn, List<VirtualRelationEntry<FakeRelationDef>> buffer) { }
    public void SnapshotVirtualRelationPeers(object record, FakePawn subject, List<FakePawn> peersBuffer) { }
    public bool RemoveVirtualRelation(FakePawn pawn, FakeRelationDef def, object record) => false;
    public void CleanupUnusedVirtualRecords() { }
    public string DescribePawn(FakePawn? pawn) => pawn?.Id ?? "<null>";
    public string DescribeRelation(FakeRelationDef? def) => def?.Name ?? "<null>";
  }

  [Fact]
  public void CleanOffMapWorldPawns_SkipsEmptyPawnsInO1WithoutEvaluatingRoleOrSnapshot()
  {
    var emptyPawn1 = new FakePawn("Empty1", WorldOffMapRole);
    var emptyPawn2 = new FakePawn("Empty2", WorldOffMapRole);
    int expensiveEvaluations = 0;
    var accessor = new CountingEmptySkipAccessor(() => expensiveEvaluations++);

    int severed = RelationCleanupEngine.CleanOffMapWorldPawns<FakePawn, FakeRelationDef, CountingEmptySkipAccessor>(
      accessor,
      [emptyPawn1, emptyPawn2],
      RelationCleanupOptions.Default);

    Assert.Equal(0, severed);
    Assert.Equal(0, expensiveEvaluations);
  }

  [Fact]
  public void CleanForTrigger_AsymmetricParentRelation_SeversChildLinkWhenMotherDiesOrExits()
  {
    var colonistChild = new FakePawn("ColonistChild", ColonistRole);
    var raiderMotherDead = new FakePawn(
      "RaiderMotherDead",
      new PawnRoleInfo(false, false, true, true, true, false));
    var raiderMotherExiting = new FakePawn("RaiderMotherExiting", WorldOffMapRole);

    // Only the child holds the direct Parent relation; the mother has zero outgoing relations.
    colonistChild.AddDirectedRelation(BloodParent, raiderMotherDead);
    colonistChild.AddDirectedRelation(BloodParent, raiderMotherExiting);
    Assert.Equal(0, raiderMotherDead.RelationCount);
    Assert.Equal(1, raiderMotherDead.IncomingPeerCount);

    int severedOnDeath = RelationCleanupEngine.CleanForTrigger<FakePawn, FakeRelationDef, FakeRelationAccessor>(
      default,
      raiderMotherDead,
      RelationTrigger.Death,
      RelationCleanupOptions.Default);

    int severedOnExit = RelationCleanupEngine.CleanForTrigger<FakePawn, FakeRelationDef, FakeRelationAccessor>(
      default,
      raiderMotherExiting,
      RelationTrigger.MapExit,
      RelationCleanupOptions.Default);

    Assert.Equal(1, severedOnDeath);
    Assert.Equal(1, severedOnExit);
    Assert.Equal(0, colonistChild.RelationCount);
    Assert.Equal(0, raiderMotherDead.IncomingPeerCount);
    Assert.Equal(0, raiderMotherExiting.IncomingPeerCount);
  }

  [Fact]
  public void CleanOffMapWorldPawns_AsymmetricParentOnDeadWorldPawn_SeversChildLink()
  {
    var colonistChild = new FakePawn("ColonistChild", ColonistRole);
    var deadWorldMother = new FakePawn(
      "DeadWorldMother",
      new PawnRoleInfo(false, false, true, false, false, false));
    var deadColonistFather = new FakePawn(
      "DeadColonistFather",
      new PawnRoleInfo(true, true, true, false, false, false));

    colonistChild.AddDirectedRelation(BloodParent, deadWorldMother);
    colonistChild.AddDirectedRelation(BloodParent, deadColonistFather);

    int severed = RelationCleanupEngine.CleanOffMapWorldPawns<FakePawn, FakeRelationDef, FakeRelationAccessor>(
      default,
      [deadWorldMother, deadColonistFather],
      RelationCleanupOptions.Default);

    Assert.Equal(2, severed);
    Assert.Equal(0, colonistChild.RelationCount);
    Assert.Equal(0, deadWorldMother.IncomingPeerCount);
    Assert.Equal(0, deadColonistFather.IncomingPeerCount);
  }

  [Fact]
  public async Task CleanForTrigger_ConcurrentAsymmetricParentPairs_IsThreadSafeAndDeadlockFree()
  {
    const int pairCount = 100;
    var pairs = new (FakePawn Child, FakePawn Mother)[pairCount];
    for (int i = 0; i < pairCount; i++)
    {
      var child = new FakePawn($"Child_{i}", ColonistRole);
      var mother = new FakePawn($"Mother_{i}", WorldOffMapRole);
      child.AddDirectedRelation(BloodParent, mother);
      pairs[i] = (child, mother);
    }

    var options = RelationCleanupOptions.Default;

    Task[] tasks = Enumerable.Range(0, pairCount * 2).Select(idx => Task.Run(() =>
    {
      (FakePawn child, FakePawn mother) = pairs[idx % pairCount];
      if (idx % 2 == 0)
      {
        RelationCleanupEngine.CleanForTrigger<FakePawn, FakeRelationDef, FakeRelationAccessor>(
          default, mother, RelationTrigger.Death, options);
      }
      else
      {
        RelationCleanupEngine.CleanForTrigger<FakePawn, FakeRelationDef, FakeRelationAccessor>(
          default, child, RelationTrigger.PermanentDeath, options);
      }
    })).ToArray();

    await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

    foreach ((FakePawn child, FakePawn mother) in pairs)
    {
      Assert.Equal(0, child.RelationCount);
      Assert.Equal(0, mother.IncomingPeerCount);
    }
  }

  [Fact]
  public async Task CleanForTrigger_ConcurrentOpposingPairs_IsThreadSafeAndDeadlockFree()
  {
    const int pairCount = 100;
    var pairs = new (FakePawn Left, FakePawn Right)[pairCount];
    for (int i = 0; i < pairCount; i++)
    {
      var left = new FakePawn($"Left_{i}", WorldOffMapRole);
      var right = new FakePawn($"Right_{i}", ColonistRole);
      left.AddMutualRelation(BloodSibling, right);
      left.AddMutualRelation(MarriageSpouse, right);
      pairs[i] = (left, right);
    }

    var options = RelationCleanupOptions.Default;

    // Hammer both sides concurrently in opposite lock orders to test deadlock freedom.
    Task[] tasks = Enumerable.Range(0, pairCount * 2).Select(idx => Task.Run(() =>
    {
      (FakePawn left, FakePawn right) = pairs[idx % pairCount];
      if (idx % 2 == 0)
      {
        RelationCleanupEngine.CleanForTrigger<FakePawn, FakeRelationDef, FakeRelationAccessor>(
          default, left, RelationTrigger.MapExit, options);
      }
      else
      {
        RelationCleanupEngine.CleanForTrigger<FakePawn, FakeRelationDef, FakeRelationAccessor>(
          default, right, RelationTrigger.PermanentDeath, options);
      }
    })).ToArray();

    await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

    foreach ((FakePawn left, FakePawn right) in pairs)
    {
      Assert.Equal(0, left.RelationCount);
      Assert.Equal(0, right.RelationCount);
    }
  }

  private sealed class FakeWorldPawn
  {
    public string Id { get; }
    public WorldPawnPruneInfo Info { get; set; }
    public object SyncRoot { get; } = new();
    public bool Discarded { get; set; }
    public bool AllowDiscard { get; set; } = true;

    public FakeWorldPawn(string id, WorldPawnPruneInfo info)
    {
      Id = id;
      Info = info;
    }
  }

  private readonly struct FakeWorldPawnPruneAccessor : IWorldPawnPruneAccessor<FakeWorldPawn>
  {
    private readonly Action? _onInspect;

    public FakeWorldPawnPruneAccessor(Action? onInspect = null)
    {
      _onInspect = onInspect;
    }

    public WorldPawnPruneInfo GetWorldPawnPruneInfo(FakeWorldPawn? pawn)
    {
      _onInspect?.Invoke();
      return pawn?.Info ?? default;
    }

    public bool TryDiscardWorldPawn(FakeWorldPawn pawn)
    {
      if (!pawn.AllowDiscard)
      {
        return false;
      }

      lock (pawn.SyncRoot)
      {
        if (pawn.Discarded)
        {
          return false;
        }

        pawn.Discarded = true;
        return true;
      }
    }

    public string DescribePawn(FakeWorldPawn? pawn) => pawn?.Id ?? "<null>";
  }

  [Fact]
  public void PruneUnprotectedOffMapWorldPawns_SkipsInO1WhenDisabledOrBelowTotalCount()
  {
    int inspections = 0;
    var accessor = new FakeWorldPawnPruneAccessor(() => inspections++);
    var candidate = new FakeWorldPawn(
      "P1",
      new WorldPawnPruneInfo(WorldOffMapRole, false, false, false));

    int deletedDisabled = RelationCleanupEngine.PruneUnprotectedOffMapWorldPawns(
      accessor,
      [candidate],
      RelationCleanupOptions.Default with { UnprotectedOffMapWorldPawnThreshold = 1 });
    Assert.Equal(0, deletedDisabled);
    Assert.Equal(0, inspections);

    RelationCleanupOptions thresholdTwo = RelationCleanupOptions.Default with
    {
      DeleteUnprotectedOffMapWorldPawns = true,
      UnprotectedOffMapWorldPawnThreshold = 2,
    };
    int deletedBelowTotal = RelationCleanupEngine.PruneUnprotectedOffMapWorldPawns(
      accessor,
      [candidate],
      thresholdTwo);
    Assert.Equal(0, deletedBelowTotal);
    Assert.Equal(0, inspections);
  }

  [Fact]
  public void PruneUnprotectedOffMapWorldPawns_DoesNotDeleteWhenEligibleBelowThreshold()
  {
    var eligible = new FakeWorldPawn(
      "Eligible",
      new WorldPawnPruneInfo(WorldOffMapRole, false, false, false));
    var onMap = new FakeWorldPawn(
      "OnMap",
      new WorldPawnPruneInfo(WorldOnMapRole, true, false, false));
    var leader = new FakeWorldPawn(
      "Leader",
      new WorldPawnPruneInfo(new PawnRoleInfo(false, false, false, false, false, true), false, false, false));
    var questPawn = new FakeWorldPawn(
      "Quest",
      new WorldPawnPruneInfo(WorldOffMapRole, false, true, false));
    var related = new FakeWorldPawn(
      "Related",
      new WorldPawnPruneInfo(WorldOffMapRole, false, false, true));

    int? notifiedCount = null;
    RelationCleanupOptions options = RelationCleanupOptions.Default with
    {
      DeleteUnprotectedOffMapWorldPawns = true,
      UnprotectedOffMapWorldPawnThreshold = 2,
    };

    int deleted = RelationCleanupEngine.PruneUnprotectedOffMapWorldPawns(
      new FakeWorldPawnPruneAccessor(),
      [eligible, onMap, leader, questPawn, related],
      options,
      c => notifiedCount = c);

    Assert.Equal(0, deleted);
    Assert.Null(notifiedCount);
    Assert.False(eligible.Discarded);
    Assert.False(onMap.Discarded);
    Assert.False(leader.Discarded);
    Assert.False(questPawn.Discarded);
    Assert.False(related.Discarded);
  }

  [Fact]
  public void PruneUnprotectedOffMapWorldPawns_DeletesAllEligibleAtOrAboveThreshold_AndReportsCount()
  {
    var eligible1 = new FakeWorldPawn(
      "Eligible1",
      new WorldPawnPruneInfo(WorldOffMapRole, false, false, false));
    var eligible2 = new FakeWorldPawn(
      "Eligible2",
      new WorldPawnPruneInfo(WorldOffMapRole, false, false, false));
    var eligible3 = new FakeWorldPawn(
      "Eligible3",
      new WorldPawnPruneInfo(new PawnRoleInfo(false, false, true, false, false, false), false, false, false));
    var colonist = new FakeWorldPawn(
      "Colonist",
      new WorldPawnPruneInfo(new PawnRoleInfo(true, true, false, false, false, false), false, false, false));
    var questPawn = new FakeWorldPawn(
      "Quest",
      new WorldPawnPruneInfo(WorldOffMapRole, false, true, false));
    var related = new FakeWorldPawn(
      "Related",
      new WorldPawnPruneInfo(WorldOffMapRole, false, false, true));

    var notifications = new List<int>();
    var logs = new List<string>();
    RelationCleanupOptions options = RelationCleanupOptions.Default with
    {
      DeleteUnprotectedOffMapWorldPawns = true,
      UnprotectedOffMapWorldPawnThreshold = 2,
      VerboseLogging = true,
    };

    int deleted = RelationCleanupEngine.PruneUnprotectedOffMapWorldPawns(
      new FakeWorldPawnPruneAccessor(),
      [eligible1, colonist, eligible2, questPawn, related, eligible3],
      options,
      notifications.Add,
      logs.Add);

    Assert.Equal(3, deleted);
    Assert.Equal([3], notifications);
    Assert.Equal(3, logs.Count);
    Assert.True(eligible1.Discarded);
    Assert.True(eligible2.Discarded);
    Assert.True(eligible3.Discarded);
    Assert.False(colonist.Discarded);
    Assert.False(questPawn.Discarded);
    Assert.False(related.Discarded);
  }

  [Fact]
  public void PruneUnprotectedOffMapWorldPawns_DoesNotNotifyWhenAllDiscardsFail()
  {
    var eligible1 = new FakeWorldPawn(
      "E1",
      new WorldPawnPruneInfo(WorldOffMapRole, false, false, false))
    {
      AllowDiscard = false,
    };
    var eligible2 = new FakeWorldPawn(
      "E2",
      new WorldPawnPruneInfo(WorldOffMapRole, false, false, false))
    {
      AllowDiscard = false,
    };

    var notifications = new List<int>();
    RelationCleanupOptions options = RelationCleanupOptions.Default with
    {
      DeleteUnprotectedOffMapWorldPawns = true,
      UnprotectedOffMapWorldPawnThreshold = 2,
    };

    int deleted = RelationCleanupEngine.PruneUnprotectedOffMapWorldPawns(
      new FakeWorldPawnPruneAccessor(),
      [eligible1, eligible2],
      options,
      notifications.Add);

    Assert.Equal(0, deleted);
    Assert.Empty(notifications);
  }

  [Fact]
  public void PruneUnprotectedOffMapWorldPawns_StopsScanningEarlyWhenRemainingCannotReachThreshold()
  {
    int inspections = 0;
    var accessor = new FakeWorldPawnPruneAccessor(() => inspections++);
    var protectedInfo = new WorldPawnPruneInfo(WorldOnMapRole, true, false, false);
    var eligibleInfo = new WorldPawnPruneInfo(WorldOffMapRole, false, false, false);

    // Total = 4, threshold = 3. After 2 protected pawns, remaining 2 cannot reach 3.
    var pawns = new[]
    {
      new FakeWorldPawn("Protected1", protectedInfo),
      new FakeWorldPawn("Protected2", protectedInfo),
      new FakeWorldPawn("Eligible1", eligibleInfo),
      new FakeWorldPawn("Eligible2", eligibleInfo),
    };

    RelationCleanupOptions options = RelationCleanupOptions.Default with
    {
      DeleteUnprotectedOffMapWorldPawns = true,
      UnprotectedOffMapWorldPawnThreshold = 3,
    };

    int deleted = RelationCleanupEngine.PruneUnprotectedOffMapWorldPawns(
      accessor,
      pawns,
      options);

    Assert.Equal(0, deleted);
    Assert.Equal(2, inspections);
  }

  [Fact]
  public async Task PruneUnprotectedOffMapWorldPawns_ConcurrentCalls_AreThreadSafe()
  {
    var pawns = Enumerable.Range(0, 60)
      .Select(i => new FakeWorldPawn(
        $"Pawn_{i}",
        new WorldPawnPruneInfo(WorldOffMapRole, false, false, false)))
      .ToList();

    RelationCleanupOptions options = RelationCleanupOptions.Default with
    {
      DeleteUnprotectedOffMapWorldPawns = true,
      UnprotectedOffMapWorldPawnThreshold = 10,
    };

    int totalReported = 0;
    Task[] tasks = Enumerable.Range(0, 8)
      .Select(_ => Task.Run(() =>
      {
        RelationCleanupEngine.PruneUnprotectedOffMapWorldPawns(
          new FakeWorldPawnPruneAccessor(),
          pawns,
          options,
          count => Interlocked.Add(ref totalReported, count));
      }))
      .ToArray();

    await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

    Assert.Equal(60, totalReported);
    Assert.All(pawns, p => Assert.True(p.Discarded));
  }

  [Fact]
  public void PruneUnprotectedOffMapWorldPawns_DeletesVanishedMapPawn_PreservesIntactCorpseOnMap()
  {
    var vanishedButcheredOrVaporized = new FakeWorldPawn(
      "VanishedOnMap",
      new WorldPawnPruneInfo(
        new PawnRoleInfo(
          IsColonist: false,
          IsPlayerFaction: false,
          IsDead: true,
          IsResurrectable: false,
          IsOnColonistMap: false,
          IsActiveFactionLeader: false),
        IsOnAnyMap: false,
        IsProtectedByGameState: false,
        HasAnyRelation: false));
    var intactCorpseOnMap = new FakeWorldPawn(
      "IntactCorpseOnMap",
      new WorldPawnPruneInfo(
        new PawnRoleInfo(
          IsColonist: false,
          IsPlayerFaction: false,
          IsDead: true,
          IsResurrectable: true,
          IsOnColonistMap: true,
          IsActiveFactionLeader: false),
        IsOnAnyMap: true,
        IsProtectedByGameState: true,
        HasAnyRelation: false));

    RelationCleanupOptions options = RelationCleanupOptions.Default with
    {
      DeleteUnprotectedOffMapWorldPawns = true,
      UnprotectedOffMapWorldPawnThreshold = 1,
    };

    int deleted = RelationCleanupEngine.PruneUnprotectedOffMapWorldPawns(
      new FakeWorldPawnPruneAccessor(),
      [vanishedButcheredOrVaporized, intactCorpseOnMap],
      options);

    Assert.Equal(1, deleted);
    Assert.True(vanishedButcheredOrVaporized.Discarded);
    Assert.False(intactCorpseOnMap.Discarded);
  }

  [Fact]
  public void CleanOffMapWorldPawns_DeadWorldPawnWithCorpseOnMap_SeversDirectAndVirtualRelations()
  {
    var store = new FakeRelationshipRecordStore();
    FakeRelationshipRecord motherRecord = store.Create("Caabri");
    FakeRelationshipRecord fatherRecord = store.Create("Bemea");

    var deadWithCorpseOnMap = new FakePawn(
      "BaboBallou",
      new PawnRoleInfo(false, false, true, false, true, false));
    var offMapSibling = new FakePawn(
      "Dove",
      new PawnRoleInfo(false, false, true, false, false, false));
    var offMapParent = new FakePawn("OffMapParent", WorldOffMapRole);
    var livingVisitor = new FakePawn("LivingVisitor", WorldOnMapRole);

    deadWithCorpseOnMap.AddVirtualRelation(BloodParent, motherRecord);
    deadWithCorpseOnMap.AddVirtualRelation(BloodParent, fatherRecord);
    offMapSibling.AddVirtualRelation(BloodParent, motherRecord);
    offMapSibling.AddVirtualRelation(BloodParent, fatherRecord);
    deadWithCorpseOnMap.AddDirectedRelation(BloodParent, offMapParent);
    livingVisitor.AddMutualRelation(BloodSibling, offMapParent);

    var accessor = new FakeRelationAccessor(store);
    int severed = RelationCleanupEngine.CleanOffMapWorldPawns<FakePawn, FakeRelationDef, FakeRelationAccessor>(
      accessor,
      [deadWithCorpseOnMap, offMapSibling, offMapParent, livingVisitor],
      RelationCleanupOptions.Default);

    Assert.True(severed >= 3);
    Assert.Equal(0, deadWithCorpseOnMap.RelationCount);
    Assert.Equal(0, deadWithCorpseOnMap.VirtualRelationCount);
    Assert.Equal(0, offMapSibling.VirtualRelationCount);
    Assert.Empty(store.Records);
    // Living visitor on colonist map must keep its relation to offMapParent.
    Assert.Equal(1, livingVisitor.RelationCount);
    Assert.Equal(1, offMapParent.IncomingPeerCount);
  }

  [Fact]
  public void CleanForTrigger_VirtualRelations_PreservesColonistTreeUntilPermanentDeath()
  {
    var store = new FakeRelationshipRecordStore();
    FakeRelationshipRecord parentRecord = store.Create("SharedParent");

    var colonistA = new FakePawn("ColonistA", ColonistRole);
    var colonistB = new FakePawn(
      "ColonistB",
      new PawnRoleInfo(true, true, true, true, true, false));
    var raiderC = new FakePawn("RaiderC", WorldOffMapRole);

    colonistA.AddVirtualRelation(BloodParent, parentRecord);
    colonistB.AddVirtualRelation(BloodParent, parentRecord);
    raiderC.AddVirtualRelation(BloodParent, parentRecord);

    var accessor = new FakeRelationAccessor(store);

    // Raider exits map -> RaiderC loses virtual relation, ColonistA & ColonistB keep theirs.
    int severedOnExit = RelationCleanupEngine.CleanForTrigger<FakePawn, FakeRelationDef, FakeRelationAccessor>(
      accessor,
      raiderC,
      RelationTrigger.MapExit,
      RelationCleanupOptions.Default);

    Assert.Equal(1, severedOnExit);
    Assert.Equal(0, raiderC.VirtualRelationCount);
    Assert.Equal(1, colonistA.VirtualRelationCount);
    Assert.Equal(1, colonistB.VirtualRelationCount);
    Assert.Single(store.Records);

    // Resurrectable dead colonist B on Death trigger -> preserved with ColonistA.
    int severedOnDeath = RelationCleanupEngine.CleanForTrigger<FakePawn, FakeRelationDef, FakeRelationAccessor>(
      accessor,
      colonistB,
      RelationTrigger.Death,
      RelationCleanupOptions.Default);

    Assert.Equal(0, severedOnDeath);
    Assert.Equal(1, colonistA.VirtualRelationCount);
    Assert.Equal(1, colonistB.VirtualRelationCount);

    // Permanent death -> ColonistB loses virtual relation and unused record is cleaned from ColonistA.
    colonistB.Role = new PawnRoleInfo(true, true, true, false, false, false);
    int severedOnPermDeath = RelationCleanupEngine.CleanForTrigger<FakePawn, FakeRelationDef, FakeRelationAccessor>(
      accessor,
      colonistB,
      RelationTrigger.PermanentDeath,
      RelationCleanupOptions.Default);

    Assert.Equal(1, severedOnPermDeath);
    Assert.Equal(0, colonistB.VirtualRelationCount);
    Assert.Equal(0, colonistA.VirtualRelationCount);
    Assert.Empty(store.Records);
  }

  [Fact]
  public void SeverRelations_RemovesMatchingVirtualRelationsAndCleansUnusedRecords()
  {
    var store = new FakeRelationshipRecordStore();
    FakeRelationshipRecord bloodRec = store.Create("BloodRec");
    FakeRelationshipRecord bondRec = store.Create("BondRec");

    var pawnA = new FakePawn("A", WorldOffMapRole);
    var pawnB = new FakePawn("B", WorldOffMapRole);
    pawnA.AddVirtualRelation(BloodParent, bloodRec);
    pawnB.AddVirtualRelation(BloodParent, bloodRec);
    pawnA.AddVirtualRelation(AnimalBond, bondRec);
    pawnB.AddVirtualRelation(AnimalBond, bondRec);

    var accessor = new FakeRelationAccessor(store);
    int severed = RelationCleanupEngine.SeverRelations<FakePawn, FakeRelationDef, FakeRelationAccessor>(
      accessor,
      pawnA,
      def => def.Category == RelationCategory.Blood);

    Assert.Equal(1, severed);
    Assert.Equal(1, pawnA.VirtualRelationCount);
    Assert.Equal(1, pawnB.VirtualRelationCount);
    Assert.Single(store.Records);
    Assert.Same(bondRec, store.Records[0]);
  }

  [Fact]
  public async Task CleanForTrigger_ConcurrentVirtualRelationPairs_IsThreadSafeAndDeadlockFree()
  {
    const int pairCount = 100;
    var store = new FakeRelationshipRecordStore();
    var pairs = new (FakePawn Left, FakePawn Right, FakeRelationshipRecord Record)[pairCount];
    for (int i = 0; i < pairCount; i++)
    {
      FakeRelationshipRecord rec = store.Create($"Rec_{i}");
      var left = new FakePawn($"Left_{i}", WorldOffMapRole);
      var right = new FakePawn($"Right_{i}", ColonistRole);
      left.AddVirtualRelation(BloodParent, rec);
      right.AddVirtualRelation(BloodParent, rec);
      pairs[i] = (left, right, rec);
    }

    var accessor = new FakeRelationAccessor(store);
    var options = RelationCleanupOptions.Default;

    Task[] tasks = Enumerable.Range(0, pairCount * 2).Select(idx => Task.Run(() =>
    {
      (FakePawn left, FakePawn right, _) = pairs[idx % pairCount];
      if (idx % 2 == 0)
      {
        RelationCleanupEngine.CleanForTrigger<FakePawn, FakeRelationDef, FakeRelationAccessor>(
          accessor, left, RelationTrigger.MapExit, options);
      }
      else
      {
        RelationCleanupEngine.CleanForTrigger<FakePawn, FakeRelationDef, FakeRelationAccessor>(
          accessor, right, RelationTrigger.PermanentDeath, options);
      }
    })).ToArray();

    await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

    foreach ((FakePawn left, FakePawn right, _) in pairs)
    {
      Assert.Equal(0, left.VirtualRelationCount);
      Assert.Equal(0, right.VirtualRelationCount);
    }
    Assert.Empty(store.Records);
  }
}
