# VN Library 1.81.4

A small update to 1.81.2 for **Continue** in TV Mode (Wallpaper view). It includes the 1.81.3 visual fixes, which were not
released separately.

## Continue
- **Mouse:** a single click on a game under **Also in progress** or **Play Next** opens that game's action menu (Play, Details,
  favorites, Play Next, Controller settings, More actions). A **double click** starts that game right away, once. VN Library waits
  for your system's double-click time before opening the menu, so the menu doesn't flash during a double click. The usual launch
  checks still apply. Controller buttons are unchanged: A Continue / Play, Y Details, X Game menu.
- **Label:** "CONTINUE READING" above the title uses the theme's accent colour, the same blue as "IN YOUR LIBRARY" and "FAVORITE"
  in the Library. It follows Light and Dark.
- **Buttons:** **Continue** and **Details** now match the Library's **Play** and **Details** in height, padding, text and focus
  ring. They sit a little lower, with room for the whole focus glow.
- **List (1.81.3):** the games at the lower right sit a little lower, so more of the wallpaper shows. The bottom row keeps room
  for its focus ring.
- **Fixed (1.81.3):** the hard horizontal line under the list and the vertical line near the right edge are gone. A shade layer
  behind the list ended abruptly. It has been removed, and the cards keep their own background.

## Updating
- From 1.59.0 or later: Settings › About & updates › **Check for updates** › **Update** › **Restart now**. Your library, settings,
  artwork and phone pairing are kept, and the previous version stays beside the program folder.
- New install: extract `VNLibrary-win-x64-1.81.4.zip` into a folder of its own and run `VNLibrary.exe`. No .NET install is needed.
  `SHA256SUMS.txt` has the ZIP's checksum. Windows SmartScreen may warn the first time because the build isn't code-signed:
  **More info › Run anyway**.
