using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Stop_Random_Relation;

/// <summary>
/// Pure domain predicates inspecting RimWorld <see cref="Pawn"/>,
/// <see cref="Map"/>, and <see cref="PawnRelationDef"/> state.
/// </summary>
/// <remarks>
/// All predicate evaluations run in <c>O(1)</c> time and <c>O(1)</c> space.
/// </remarks>
public static class PawnStateEvaluator
{
  /// <summary>
  /// Determines whether <paramref name="pawn"/> is a free colonist belonging
  /// to the player's faction.
  /// </summary>
  /// <param name="pawn">The pawn to evaluate.</param>
  /// <returns><c>true</c> if the pawn is a player colonist; otherwise <c>false</c>.</returns>
  public static bool IsColonist(Pawn? pawn)
  {
    return pawn != null
      && pawn.Faction != null
      && pawn.Faction.IsPlayer
      && pawn.IsFreeColonist;
  }

  /// <summary>
  /// Determines whether <paramref name="pawn"/> belongs to the player's faction
  /// (including colonists, colony animals, and player-controlled mechanoids).
  /// </summary>
  /// <param name="pawn">The pawn to evaluate.</param>
  /// <returns><c>true</c> if the pawn's faction is the player faction.</returns>
  public static bool IsPlayerFaction(Pawn? pawn)
  {
    return pawn?.Faction != null && pawn.Faction.IsPlayer;
  }

  /// <summary>
  /// Determines whether <paramref name="map"/> is an active colonist map
  /// (either a player home map or any active map containing free colonists).
  /// </summary>
  /// <param name="map">The map to evaluate.</param>
  /// <returns><c>true</c> if the map is a colonist map; otherwise <c>false</c>.</returns>
  public static bool IsColonistMap(Map? map)
  {
    if (map == null || map.Disposed)
    {
      return false;
    }

    return map.IsPlayerHome || (map.mapPawns != null && map.mapPawns.FreeColonistsCount > 0);
  }

  /// <summary>
  /// Determines whether <paramref name="pawn"/> currently references an intact,
  /// non-destroyed, non-discarded <see cref="Corpse"/>.
  /// </summary>
  /// <param name="pawn">The pawn to evaluate.</param>
  /// <returns><c>true</c> if the pawn has an intact corpse; otherwise <c>false</c>.</returns>
  public static bool HasIntactCorpse(Pawn? pawn)
  {
    Corpse? corpse = pawn?.Corpse;
    return corpse != null && !corpse.Destroyed && !corpse.Discarded;
  }

  /// <summary>
  /// Determines whether <paramref name="pawn"/> has permanently vanished
  /// (dead or destroyed, not spawned on any map, and without an intact corpse,
  /// e.g., butchered, cremated, or vaporized by an explosion while on a map).
  /// </summary>
  /// <param name="pawn">The pawn to evaluate.</param>
  /// <returns><c>true</c> if the pawn has vanished without an intact corpse; otherwise <c>false</c>.</returns>
  public static bool IsVanished(Pawn? pawn)
  {
    return pawn != null
      && !pawn.Spawned
      && (pawn.Dead || pawn.Destroyed)
      && !HasIntactCorpse(pawn);
  }

  /// <summary>
  /// Determines whether <paramref name="pawn"/> is currently spawned or held
  /// (e.g., carried or in a bed/container) on an active colonist map.
  /// </summary>
  /// <param name="pawn">The pawn to evaluate.</param>
  /// <returns><c>true</c> if the pawn is present on a colonist map; otherwise <c>false</c>.</returns>
  public static bool IsOnColonistMap(Pawn? pawn)
  {
    if (pawn == null || IsVanished(pawn))
    {
      return false;
    }

    Map? map = pawn.Map ?? pawn.MapHeld;
    return IsColonistMap(map);
  }

  /// <summary>
  /// Determines whether a deceased <paramref name="pawn"/> still has a corpse
  /// capable of being resurrected (not destroyed, discarded, or desiccated).
  /// </summary>
  /// <param name="pawn">The deceased pawn to evaluate.</param>
  /// <returns>
  /// <c>true</c> if <paramref name="pawn"/> is dead and still resurrectable;
  /// <c>false</c> if alive or permanently unresurrectable.
  /// </returns>
  public static bool IsResurrectable(Pawn? pawn)
  {
    if (pawn == null || !pawn.Dead || !HasIntactCorpse(pawn))
    {
      return false;
    }

    if (pawn.HasDeathRefusalOrResurrecting)
    {
      return true;
    }

    Corpse corpse = pawn.Corpse!;
    bool isDesiccated = corpse.CurRotDrawMode == RotDrawMode.Dessicated
      || corpse.GetComp<CompRottable>()?.Stage == RotStage.Dessicated;
    return IsResurrectableState(
      isDead: true,
      hasIntactCorpse: true,
      hasDeathRefusalOrResurrecting: false,
      isDesiccated: isDesiccated);
  }

  /// <summary>
  /// Determines whether <paramref name="pawn"/> is dead or destroyed and can no
  /// longer be resurrected.
  /// </summary>
  /// <param name="pawn">The pawn to evaluate.</param>
  /// <returns><c>true</c> if dead or destroyed and unresurrectable; otherwise <c>false</c>.</returns>
  public static bool IsUnresurrectable(Pawn? pawn)
  {
    return pawn != null && (pawn.Dead || pawn.Destroyed) && !IsResurrectable(pawn);
  }

  /// <summary>
  /// Determines whether <paramref name="pawn"/> is the living leader of an
  /// active faction.
  /// </summary>
  /// <param name="pawn">The pawn to evaluate.</param>
  /// <returns><c>true</c> if the pawn is a living faction leader; otherwise <c>false</c>.</returns>
  public static bool IsActiveFactionLeader(Pawn? pawn)
  {
    return pawn != null
      && !pawn.Dead
      && !pawn.Destroyed
      && pawn.Faction != null
      && pawn.Faction.leader == pawn;
  }

  /// <summary>
  /// Classifies a RimWorld <see cref="PawnRelationDef"/> into a
  /// <see cref="RelationCategory"/> for policy evaluation.
  /// </summary>
  /// <param name="def">The relation definition to classify.</param>
  /// <returns>
  /// <see cref="RelationCategory.Blood"/> for biological blood relations,
  /// <see cref="RelationCategory.MarriageOrRomance"/> for spouse/romance
  /// relations, or <see cref="RelationCategory.None"/> otherwise.
  /// </returns>
  public static RelationCategory GetRelationCategory(PawnRelationDef? def)
  {
    if (def == null)
    {
      return RelationCategory.None;
    }

    if (def.familyByBloodRelation || def == PawnRelationDefOf.ParentBirth)
    {
      return RelationCategory.Blood;
    }

    if (def == PawnRelationDefOf.Spouse
      || def == PawnRelationDefOf.Fiance
      || def == PawnRelationDefOf.Lover
      || def == PawnRelationDefOf.ExSpouse
      || def == PawnRelationDefOf.ExLover)
    {
      return RelationCategory.MarriageOrRomance;
    }

    return RelationCategory.None;
  }

  /// <summary>
  /// Pure value evaluation determining whether a pawn with the given flags has
  /// permanently vanished without a spawned body or intact corpse.
  /// </summary>
  /// <param name="isSpawned">Whether the pawn is currently spawned on a map.</param>
  /// <param name="isDead">Whether the pawn is marked dead.</param>
  /// <param name="isDestroyed">Whether the pawn thing is marked destroyed.</param>
  /// <param name="hasIntactCorpse">Whether the pawn still has a non-destroyed, non-discarded corpse.</param>
  /// <returns><c>true</c> if vanished; otherwise <c>false</c>.</returns>
  public static bool IsVanishedState(
    bool isSpawned,
    bool isDead,
    bool isDestroyed,
    bool hasIntactCorpse)
  {
    return !isSpawned && (isDead || isDestroyed) && !hasIntactCorpse;
  }

  /// <summary>
  /// Pure value evaluation determining whether a pawn (or its intact corpse) is
  /// currently present on any map, returning <c>false</c> for vanished pawns
  /// even if stale container or map-held references remain.
  /// </summary>
  /// <param name="isSpawned">Whether the pawn is spawned on a map.</param>
  /// <param name="hasDirectMap">Whether <c>pawn.Map != null</c>.</param>
  /// <param name="hasHeldMap">Whether <c>pawn.MapHeld != null</c>.</param>
  /// <param name="isDead">Whether the pawn is dead.</param>
  /// <param name="isDestroyed">Whether the pawn is destroyed.</param>
  /// <param name="hasIntactCorpse">Whether the pawn has a non-destroyed, non-discarded corpse.</param>
  /// <param name="isCorpseSpawned">Whether the corpse is spawned on a map.</param>
  /// <param name="hasCorpseHeldMap">Whether <c>corpse.MapHeld != null</c>.</param>
  /// <returns><c>true</c> if the pawn or its intact corpse is on any map; otherwise <c>false</c>.</returns>
  public static bool IsOnAnyMapState(
    bool isSpawned,
    bool hasDirectMap,
    bool hasHeldMap,
    bool isDead,
    bool isDestroyed,
    bool hasIntactCorpse,
    bool isCorpseSpawned,
    bool hasCorpseHeldMap)
  {
    if (isSpawned || hasDirectMap)
    {
      return true;
    }

    if (IsVanishedState(isSpawned, isDead, isDestroyed, hasIntactCorpse))
    {
      return false;
    }

    if (hasHeldMap)
    {
      return true;
    }

    return isDead && hasIntactCorpse && (isCorpseSpawned || hasCorpseHeldMap);
  }

  /// <summary>
  /// Pure value evaluation determining whether a pawn can still be resurrected
  /// based on death status, intact corpse availability, death refusal, and desiccation.
  /// </summary>
  /// <param name="isDead">Whether the pawn is dead.</param>
  /// <param name="hasIntactCorpse">Whether the pawn has a non-destroyed, non-discarded corpse.</param>
  /// <param name="hasDeathRefusalOrResurrecting">Whether death refusal or active resurrection is present.</param>
  /// <param name="isDesiccated">Whether the corpse has desiccated.</param>
  /// <returns><c>true</c> if resurrectable; otherwise <c>false</c>.</returns>
  public static bool IsResurrectableState(
    bool isDead,
    bool hasIntactCorpse,
    bool hasDeathRefusalOrResurrecting,
    bool isDesiccated)
  {
    if (!isDead || !hasIntactCorpse)
    {
      return false;
    }

    return hasDeathRefusalOrResurrecting || !isDesiccated;
  }

  /// <summary>
  /// Pure value evaluation determining whether colony captivity protection
  /// applies (living, non-destroyed prisoners or slaves only).
  /// </summary>
  /// <param name="isDead">Whether the pawn is dead.</param>
  /// <param name="isDestroyed">Whether the pawn is destroyed.</param>
  /// <param name="isPrisonerOrSlave">Whether the pawn carries prisoner or slave status.</param>
  /// <returns><c>true</c> if protected as a living captive; otherwise <c>false</c>.</returns>
  public static bool ShouldProtectCaptiveState(
    bool isDead,
    bool isDestroyed,
    bool isPrisonerOrSlave)
  {
    return !isDead && !isDestroyed && isPrisonerOrSlave;
  }

  /// <summary>
  /// Projects a live RimWorld <see cref="Pawn"/> into an immutable
  /// <see cref="PawnRoleInfo"/> value for policy evaluation.
  /// </summary>
  /// <param name="pawn">The pawn to inspect.</param>
  /// <returns>An immutable <see cref="PawnRoleInfo"/> snapshot.</returns>
  public static PawnRoleInfo GetRoleInfo(Pawn? pawn)
  {
    if (pawn == null)
    {
      return default;
    }

    return new PawnRoleInfo(
      IsColonist: IsColonist(pawn),
      IsPlayerFaction: IsPlayerFaction(pawn),
      IsDead: pawn.Dead || pawn.Destroyed,
      IsResurrectable: IsResurrectable(pawn),
      IsOnColonistMap: IsOnColonistMap(pawn),
      IsActiveFactionLeader: IsActiveFactionLeader(pawn));
  }

  /// <summary>
  /// Returns a concise diagnostic string describing <paramref name="pawn"/>.
  /// </summary>
  /// <param name="pawn">The pawn to describe.</param>
  /// <returns>A short human-readable identifier.</returns>
  public static string DescribePawn(Pawn? pawn)
  {
    return pawn == null ? "<null>" : $"{pawn.LabelShort} ({pawn.ThingID})";
  }

  /// <summary>
  /// Determines whether <paramref name="pawn"/> (or its intact corpse/holder) is
  /// currently spawned or held on any map.
  /// </summary>
  /// <param name="pawn">The pawn to evaluate.</param>
  /// <returns><c>true</c> if the pawn is on any map; otherwise <c>false</c>.</returns>
  public static bool IsOnAnyMap(Pawn? pawn)
  {
    if (pawn == null)
    {
      return false;
    }

    bool hasIntactCorpse = HasIntactCorpse(pawn);
    Corpse? corpse = hasIntactCorpse ? pawn.Corpse : null;
    return IsOnAnyMapState(
      isSpawned: pawn.Spawned,
      hasDirectMap: pawn.Map != null,
      hasHeldMap: pawn.MapHeld != null,
      isDead: pawn.Dead,
      isDestroyed: pawn.Destroyed,
      hasIntactCorpse: hasIntactCorpse,
      isCorpseSpawned: corpse != null && corpse.Spawned,
      hasCorpseHeldMap: corpse != null && corpse.MapHeld != null);
  }

  /// <summary>
  /// Determines whether <paramref name="pawn"/> currently has any direct or
  /// incoming relationship preserved on its <see cref="Pawn_RelationsTracker"/>.
  /// </summary>
  /// <param name="pawn">The pawn to evaluate.</param>
  /// <returns><c>true</c> if any relation exists; otherwise <c>false</c>.</returns>
  public static bool HasAnyProtectedRelation(Pawn? pawn)
  {
    Pawn_RelationsTracker? relations = pawn?.relations;
    if (relations == null)
    {
      return false;
    }

    lock (relations)
    {
      if (relations.RelatedToAnyoneOrAnyoneRelatedToMe)
      {
        return true;
      }

      if (relations.DirectRelations != null && relations.DirectRelations.Count > 0)
      {
        return true;
      }

      return relations.VirtualRelations != null && relations.VirtualRelations.Count > 0;
    }
  }

  /// <summary>
  /// Determines whether <paramref name="pawn"/> must be retained because of
  /// essential RimWorld world state (quests, caravans, kidnapping, transport
  /// pods, forceful pins, colony captivity, or already being discarded).
  /// </summary>
  /// <param name="pawn">The world pawn to evaluate.</param>
  /// <param name="worldPawns">The active <see cref="WorldPawns"/> manager.</param>
  /// <returns><c>true</c> if the pawn is protected by game state; otherwise <c>false</c>.</returns>
  public static bool IsProtectedByWorldState(Pawn? pawn, WorldPawns? worldPawns)
  {
    if (pawn == null || pawn.Discarded)
    {
      return true;
    }

    // Check O(1) WorldPawns hash/dictionary lookups before heavier world queries.
    if (worldPawns != null
      && (!worldPawns.Contains(pawn)
        || worldPawns.ForcefullyKeptPawns.Contains(pawn)
        || worldPawns.PawnSourced(pawn)
        || worldPawns.IsBeingDiscarded(pawn)))
    {
      return true;
    }

    // Dead/destroyed former prisoners/slaves retain guest prisoner/slave flags even
    // after their corpse is destroyed, so only living non-destroyed captives are protected.
    if (ShouldProtectCaptiveState(
        pawn.Dead,
        pawn.Destroyed,
        pawn.IsPrisonerOfColony || pawn.IsSlaveOfColony)
      || (pawn.Dead && HasIntactCorpse(pawn))
      || PawnGenerator.IsBeingGenerated(pawn)
      || QuestUtility.IsReservedByQuestOrQuestBeingGenerated(pawn)
      || PawnUtility.IsKidnappedPawn(pawn)
      || PawnUtility.IsTravelingInTransportPodWorldObject(pawn))
    {
      return true;
    }

    if (worldPawns == null)
    {
      return false;
    }

    WorldPawnSituation situation = worldPawns.GetSituation(pawn);
    return situation switch
    {
      WorldPawnSituation.Free => false,
      WorldPawnSituation.Dead => false,
      // Living faction leader protection is governed by ProtectLivingFactionLeaders.
      WorldPawnSituation.FactionLeader => false,
      _ => true,
    };
  }

  /// <summary>
  /// Projects a live RimWorld world <see cref="Pawn"/> into an immutable
  /// <see cref="WorldPawnPruneInfo"/> snapshot using short-circuit evaluation
  /// from cheapest <c>O(1)</c> checks to heavier world-state queries.
  /// </summary>
  /// <param name="pawn">The world pawn to inspect.</param>
  /// <param name="worldPawns">The active <see cref="WorldPawns"/> manager.</param>
  /// <param name="protectLivingFactionLeaders">
  /// Whether living faction leaders are protected by the active configuration.
  /// </param>
  /// <returns>An immutable <see cref="WorldPawnPruneInfo"/> snapshot.</returns>
  public static WorldPawnPruneInfo GetWorldPawnPruneInfo(
    Pawn? pawn,
    WorldPawns? worldPawns,
    bool protectLivingFactionLeaders = true)
  {
    if (pawn == null || pawn.Discarded)
    {
      return new WorldPawnPruneInfo(default, IsOnAnyMap: false, IsProtectedByGameState: true, HasAnyRelation: false);
    }

    if (IsOnAnyMap(pawn))
    {
      return new WorldPawnPruneInfo(default, IsOnAnyMap: true, IsProtectedByGameState: false, HasAnyRelation: false);
    }

    bool isDeadOrDestroyed = pawn.Dead || pawn.Destroyed;
    if (IsPlayerFaction(pawn))
    {
      var playerRole = new PawnRoleInfo(
        IsColonist: IsColonist(pawn),
        IsPlayerFaction: true,
        IsDead: isDeadOrDestroyed,
        IsResurrectable: false,
        IsOnColonistMap: false,
        IsActiveFactionLeader: false);
      return new WorldPawnPruneInfo(playerRole, IsOnAnyMap: false, IsProtectedByGameState: false, HasAnyRelation: false);
    }

    bool isActiveLeader = IsActiveFactionLeader(pawn);
    if (protectLivingFactionLeaders && isActiveLeader)
    {
      var leaderRole = new PawnRoleInfo(
        IsColonist: false,
        IsPlayerFaction: false,
        IsDead: false,
        IsResurrectable: false,
        IsOnColonistMap: false,
        IsActiveFactionLeader: true);
      return new WorldPawnPruneInfo(leaderRole, IsOnAnyMap: false, IsProtectedByGameState: false, HasAnyRelation: false);
    }

    if (HasAnyProtectedRelation(pawn))
    {
      return new WorldPawnPruneInfo(default, IsOnAnyMap: false, IsProtectedByGameState: false, HasAnyRelation: true);
    }

    if (IsProtectedByWorldState(pawn, worldPawns))
    {
      return new WorldPawnPruneInfo(default, IsOnAnyMap: false, IsProtectedByGameState: true, HasAnyRelation: false);
    }

    var candidateRole = new PawnRoleInfo(
      IsColonist: false,
      IsPlayerFaction: false,
      IsDead: isDeadOrDestroyed,
      IsResurrectable: false,
      IsOnColonistMap: false,
      IsActiveFactionLeader: isActiveLeader);
    return new WorldPawnPruneInfo(candidateRole, IsOnAnyMap: false, IsProtectedByGameState: false, HasAnyRelation: false);
  }
}
