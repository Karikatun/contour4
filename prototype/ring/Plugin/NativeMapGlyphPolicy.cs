namespace SpaceJourney
{
    // Kept independent of Unity so the map's ownership and visibility rules can be checked offline.
    internal static class NativeMapGlyphPolicy
    {
        internal static bool Owned(bool inRaid, bool inLevel, bool networkExtraction) =>
            inRaid || inLevel && networkExtraction;

        internal static bool Hidden(bool wasHidden, bool mapOpen, bool floorRevealed) =>
            wasHidden || !mapOpen || !floorRevealed;

        // Stock 0.5.4: None/Idle are inactive, Complete is used, and every
        // intervening extraction state retains the active glyph.
        internal static int StateGlyph(int state) => state == 7 ? 2 : state <= 1 ? 0 : 1;

        internal static bool ShowStateGlyph(int state, int glyph) => StateGlyph(state) == glyph;

        internal static bool SuppressInitialHide(bool mapReady, bool markedMachine) => mapReady && markedMachine;

        internal static float Coordinate(float projected, float scale, float layerPosition, float layerOffset) =>
            projected * scale + layerPosition + layerOffset;
    }
}
