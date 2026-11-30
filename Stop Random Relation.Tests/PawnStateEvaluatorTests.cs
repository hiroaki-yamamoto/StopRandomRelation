using Xunit;

namespace Stop_Random_Relation.Tests;

public class PawnStateEvaluatorTests
{
  [Fact]
  public void IsVanishedState_ReturnsTrue_WhenDeadOrDestroyedWithoutSpawnedBodyOrIntactCorpse()
  {
    // Corpse butchered / cremated / exploded after death.
    Assert.True(PawnStateEvaluator.IsVanishedState(
      isSpawned: false,
      isDead: true,
      isDestroyed: true,
      hasIntactCorpse: false));

    // Directly destroyed/vaporized without Pawn.Kill setting Dead.
    Assert.True(PawnStateEvaluator.IsVanishedState(
      isSpawned: false,
      isDead: false,
      isDestroyed: true,
      hasIntactCorpse: false));

    // Intact corpse still exists -> not vanished.
    Assert.False(PawnStateEvaluator.IsVanishedState(
      isSpawned: false,
      isDead: true,
      isDestroyed: true,
      hasIntactCorpse: true));

    // Living spawned or living unspawned (e.g., cryptosleep / carried) -> not vanished.
    Assert.False(PawnStateEvaluator.IsVanishedState(
      isSpawned: true,
      isDead: false,
      isDestroyed: false,
      hasIntactCorpse: false));
    Assert.False(PawnStateEvaluator.IsVanishedState(
      isSpawned: false,
      isDead: false,
      isDestroyed: false,
      hasIntactCorpse: false));
  }

  [Fact]
  public void IsOnAnyMapState_ReturnsFalse_WhenVanishedEvenWithStaleMapHeldOrDestroyedCorpse()
  {
    // Butchered or vaporized on map: stale MapHeld or destroyed corpse reference must not keep IsOnAnyMap true.
    Assert.False(PawnStateEvaluator.IsOnAnyMapState(
      isSpawned: false,
      hasDirectMap: false,
      hasHeldMap: true,
      isDead: true,
      isDestroyed: true,
      hasIntactCorpse: false,
      isCorpseSpawned: false,
      hasCorpseHeldMap: true));

    // Direct Pawn.Destroy vaporization on map without Kill.
    Assert.False(PawnStateEvaluator.IsOnAnyMapState(
      isSpawned: false,
      hasDirectMap: false,
      hasHeldMap: true,
      isDead: false,
      isDestroyed: true,
      hasIntactCorpse: false,
      isCorpseSpawned: false,
      hasCorpseHeldMap: false));
  }

  [Fact]
  public void IsOnAnyMapState_ReturnsTrue_ForLivingOrIntactCorpseOnMap()
  {
    // Spawned living pawn on map.
    Assert.True(PawnStateEvaluator.IsOnAnyMapState(
      isSpawned: true,
      hasDirectMap: true,
      hasHeldMap: true,
      isDead: false,
      isDestroyed: false,
      hasIntactCorpse: false,
      isCorpseSpawned: false,
      hasCorpseHeldMap: false));

    // Living unspawned pawn held on map (e.g., carried, cryptosleep casket, shuttle).
    Assert.True(PawnStateEvaluator.IsOnAnyMapState(
      isSpawned: false,
      hasDirectMap: false,
      hasHeldMap: true,
      isDead: false,
      isDestroyed: false,
      hasIntactCorpse: false,
      isCorpseSpawned: false,
      hasCorpseHeldMap: false));

    // Dead pawn with intact corpse on map (not yet butchered/vaporized).
    Assert.True(PawnStateEvaluator.IsOnAnyMapState(
      isSpawned: false,
      hasDirectMap: false,
      hasHeldMap: false,
      isDead: true,
      isDestroyed: true,
      hasIntactCorpse: true,
      isCorpseSpawned: true,
      hasCorpseHeldMap: true));

    // Dead pawn with intact corpse held in a caravan (off-map).
    Assert.False(PawnStateEvaluator.IsOnAnyMapState(
      isSpawned: false,
      hasDirectMap: false,
      hasHeldMap: false,
      isDead: true,
      isDestroyed: true,
      hasIntactCorpse: true,
      isCorpseSpawned: false,
      hasCorpseHeldMap: false));
  }

  [Fact]
  public void IsResurrectableState_RequiresIntactCorpseEvenWithDeathRefusal()
  {
    Assert.False(PawnStateEvaluator.IsResurrectableState(
      isDead: true,
      hasIntactCorpse: false,
      hasDeathRefusalOrResurrecting: true,
      isDesiccated: false));

    Assert.True(PawnStateEvaluator.IsResurrectableState(
      isDead: true,
      hasIntactCorpse: true,
      hasDeathRefusalOrResurrecting: true,
      isDesiccated: true));

    Assert.False(PawnStateEvaluator.IsResurrectableState(
      isDead: true,
      hasIntactCorpse: true,
      hasDeathRefusalOrResurrecting: false,
      isDesiccated: true));

    Assert.True(PawnStateEvaluator.IsResurrectableState(
      isDead: true,
      hasIntactCorpse: true,
      hasDeathRefusalOrResurrecting: false,
      isDesiccated: false));
  }

  [Fact]
  public void ShouldProtectCaptiveState_ExcludesDeadAndDestroyedCaptives()
  {
    Assert.True(PawnStateEvaluator.ShouldProtectCaptiveState(
      isDead: false,
      isDestroyed: false,
      isPrisonerOrSlave: true));

    Assert.False(PawnStateEvaluator.ShouldProtectCaptiveState(
      isDead: true,
      isDestroyed: true,
      isPrisonerOrSlave: true));

    Assert.False(PawnStateEvaluator.ShouldProtectCaptiveState(
      isDead: false,
      isDestroyed: true,
      isPrisonerOrSlave: true));

    Assert.False(PawnStateEvaluator.ShouldProtectCaptiveState(
      isDead: false,
      isDestroyed: false,
      isPrisonerOrSlave: false));
  }
}
