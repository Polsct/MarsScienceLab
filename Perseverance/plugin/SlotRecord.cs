// The saved record of the storage slots, one digit per slot; no KSP types, so tools/test_perseverance.cs runs it offline.
using System.Text;

namespace MSLPerseverance
{
    internal static class SlotRecord
    {
        public const int UNUSED = 0, OUT = 1, SEALED = 2, DROPPED = 3;

        public static string Write(int[] states, out int unused)
        {
            StringBuilder sb = new StringBuilder(states.Length);
            unused = 0;
            foreach (int st in states) { sb.Append((char)('0' + st)); if (st == UNUSED) unused++; }
            return sb.ToString();
        }

        // False when the record does not fit the slot count (new rover, older save). tubeSlots: slot of each sealed tube;
        // a tube without a valid one gets the next sealed slot.
        public static bool Read(string saved, int count, int[] tubeSlots, out int[] states)
        {
            states = null;
            if (string.IsNullOrEmpty(saved) || saved.Length != count) return false;
            states = new int[count];
            for (int i = 0; i < count; i++) { int st = saved[i] - '0'; states[i] = st >= UNUSED && st <= DROPPED ? st : UNUSED; }
            int si = 0;
            for (int t = 0; t < tubeSlots.Length; t++)
            {
                if (tubeSlots[t] >= 0 && tubeSlots[t] < count) continue;
                while (si < count && states[si] != SEALED) si++;
                if (si < count) tubeSlots[t] = si++;
            }
            return true;
        }

        // New rover or an older save with counts only: dropped tubes first, then the sealed ones, then the one in the bit.
        public static int[] Seed(int count, int dropped, int[] tubeSlots, bool bitTube, ref int activeSlot)
        {
            int[] states = new int[count];
            int idx = 0;
            for (int d = 0; d < dropped && idx < count; d++) states[idx++] = DROPPED;
            for (int t = 0; t < tubeSlots.Length && idx < count; t++) { tubeSlots[t] = idx; states[idx++] = SEALED; }
            if (bitTube && idx < count) { activeSlot = idx; states[idx] = OUT; }
            return states;
        }
    }
}
