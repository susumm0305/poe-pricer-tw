using System.Runtime.InteropServices;

namespace Poe2Pricer.App;

// Whether the player did something since the last question: pressed a mouse button or a key that
// moves the character. After a read by key the labels stand still while the view may move, so
// they are taken away (OverlayEngine.PlayerActed). Only the state of these few keys is asked,
// nothing is recorded.
public sealed class PlayerInput
{
    // The mouse's five buttons, W A S D, the arrow keys, space (dodge).
    private static readonly int[] Watched = [0x01, 0x02, 0x04, 0x05, 0x06, 0x57, 0x41, 0x53, 0x44, 0x25, 0x26, 0x27, 0x28, 0x20];

    // A key already held when the labels came (walking while pressing the hotkey) counts after a
    // while, so that the prices can be read at all.
    private static readonly TimeSpan HeldCounts = TimeSpan.FromSeconds(1.5);

    private readonly long[] heldSince = new long[Watched.Length];
    private long askedAt;

    public bool Acted()
    {
        long now = Environment.TickCount64;
        // Not asked for a while: a new set of labels, what is held now was held before them.
        bool anew = now - askedAt > 400, acted = false;
        askedAt = now;
        for (int i = 0; i < Watched.Length; i++)
        {
            short state = GetAsyncKeyState(Watched[i]);
            if ((state & 0x8000) == 0)
            {
                // Pressed and released between two questions.
                acted |= !anew && (state & 1) != 0;
                heldSince[i] = 0;
            }
            else if (heldSince[i] == 0)
            {
                heldSince[i] = now;
                acted |= !anew;
            }
            else if (anew)
                heldSince[i] = now;
            else
                acted |= now - heldSince[i] > HeldCounts.TotalMilliseconds;
        }
        return acted;
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}
