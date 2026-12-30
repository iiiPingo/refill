using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace Refill
{
    // Refill's own line icons, drawn as shapes so they look the same on every PC and at every size (no icon font needed).
    // Each one sits on a 24 x 24 grid and is written as a short path: M/L/H/V/Q/C/A/Z as in SVG (capitals only),
    // plus "O cx cy r" (a circle outline), "D cx cy r" (a filled dot) and "G cx cy inner outer teeth" (a cog).
    // A path that starts with "F:" is filled instead of outlined. The keys are the Segoe glyphs the code already uses,
    // so a glyph without a drawing here still shows from the font.
    static class Icons
    {
        static readonly Dictionary<char, string> Paths = new Dictionary<char, string>
        {
            [''] = "M3 10.5 L12 3 L21 10.5 M5.5 8.6 V20 H10 V14.5 H14 V20 H18.5 V8.6",                                         // Home
            [''] = "M12 3.5 V15 M7 10.5 L12 15.5 L17 10.5 M4.5 20 H19.5",                                                       // Download
            [''] = "M3 6.5 Q3 5 4.5 5 H9.5 L11.5 7 H19.5 Q21 7 21 8.5 V17.5 Q21 19 19.5 19 H4.5 Q3 19 3 17.5 Z",                // Folder
            [''] = "M3 17.5 V6.5 Q3 5 4.5 5 H9.5 L11.5 7 H18 Q19.5 7 19.5 8.5 V10 M3 17.5 L5.6 11.2 Q6 10 7.3 10 H20.4 Q21.6 10 21.2 11.2 L18.9 17.8 Q18.5 19 17.2 19 H4.5 Q3 19 3 17.5 Z",   // Folder open
            [''] = "M3.5 6 Q3.5 4.5 5 4.5 H19 Q20.5 4.5 20.5 6 V18 Q20.5 19.5 19 19.5 H5 Q3.5 19.5 3.5 18 Z M3.5 16 L8.5 11 L14 16.5 M12.5 15 L15 12.5 L20.5 18 O15.5 8.5 1.5",   // Photo
            [''] = "M6.5 7.5 V6 Q6.5 4.5 8 4.5 H19 Q20.5 4.5 20.5 6 V15 Q20.5 16.5 19 16.5 H17.5 M3.5 9 Q3.5 7.5 5 7.5 H16 Q17.5 7.5 17.5 9 V18 Q17.5 19.5 16 19.5 H5 Q3.5 19.5 3.5 18 Z M3.5 17 L7.5 13 L11.5 17 L13.5 15 L17.5 19",   // Pictures
            [''] = "M4 20 H20 M7 16.5 V11 M12 16.5 V6 M17 16.5 V13.5",                                                         // Stats
            [''] = "M9 6 H20 M9 12 H20 M9 18 H20 D4.8 6 1.2 D4.8 12 1.2 D4.8 18 1.2",                                          // List (rules)
            [''] = "M4 6.5 H20 M9 6.5 V4.5 H15 V6.5 M6 6.5 L7 19 Q7.1 20 8.1 20 H15.9 Q16.9 20 17 19 L18 6.5 M10 10.5 V16 M14 10.5 V16",   // Bin
            [''] = "M9 3.5 H15 M10 3.5 V9 L7 13 H17 L14 9 V3.5 M12 13 V20.5",                                                    // Pin (left alone)
            [''] = "O12 12 8.5 M12 7.5 V12 L15 14",                                                                             // Clock (history)
            [''] = "G12 12 6.6 8.8 8 O12 12 2.8",                                                                               // Cog (settings)
            [''] = "M8 5 L4 9 L8 13 M4 9 H14.5 Q20 9 20 14.25 Q20 19.5 14.5 19.5 H9",                                          // Undo
            [''] = "M13 4 H20 V11 M20 4 L11 13 M18 14.5 V18.5 Q18 20 16.5 20 H5.5 Q4 20 4 18.5 V7.5 Q4 6 5.5 6 H9.5",           // Open
            [''] = "M13 4 H20 V11 M20 4 L11 13 M18 14.5 V18.5 Q18 20 16.5 20 H5.5 Q4 20 4 18.5 V7.5 Q4 6 5.5 6 H9.5",           // Open in a window
            [''] = "O10.5 10.5 6.5 M15.3 15.3 L20.5 20.5",                                                                      // Search
            [''] = "M6 6 L18 18 M18 6 L6 18",                                                                                   // Close / remove
            [''] = "M6 6 L18 18 M18 6 L6 18",                                                                                   // Close
            [''] = "M14.5 6 L8.5 12 L14.5 18",                                                                                   // Chevron left (fold the menu)
            [''] = "M9.5 6 L15.5 12 L9.5 18",                                                                                    // Chevron right (open the menu)
            ['\uE712'] = "D5.5 12 1.7 D12 12 1.7 D18.5 12 1.7",                                                                    // More
            ['\uE740'] = "M13.5 4.5 H19.5 V10.5 M19.5 4.5 L13.5 10.5 M10.5 19.5 H4.5 V13.5 M4.5 19.5 L10.5 13.5",                   // Full window
            ['\uE73F'] = "M13.5 4.5 V10.5 H19.5 M13.5 10.5 L20 4 M10.5 19.5 V13.5 H4.5 M10.5 13.5 L4 20",                           // Back to a window
            // the picture editor's own (EditGlyphs)
            ['\uF701'] = "M7 3 V17 H21 M3 7 H17 V21",                                                                                // Crop
            ['\uF702'] = "M19 13 A7 7 0 1 1 16.9 7 M17.4 3.2 V7.4 H13.2",                                                             // Rotate
            ['\uF703'] = "M12 3.5 V20.5 M9 7 L3.5 17 H9 Z M15 7 L20.5 17 H15 Z",                                                      // Flip
            ['\uF704'] = "M3.5 16.5 C6.5 8.5 9.5 6 10.8 7.8 C12.2 10 7.8 16 10.2 16.8 C12.8 17.6 14 11 16.4 11.4 C18.6 11.8 16.4 16.6 20.5 15.6",   // Pen
            ['\uF705'] = "M5.5 18.5 L18.5 5.5 M9 5.5 H18.5 V15",                                                                      // Arrow
            ['\uF706'] = "M4 7 Q4 5.5 5.5 5.5 H18.5 Q20 5.5 20 7 V17 Q20 18.5 18.5 18.5 H5.5 Q4 18.5 4 17 Z",                          // Box
            ['\uF707'] = "M5.5 8 V5 H18.5 V8 M12 5 V19 M9.5 19 H14.5",                                                                // Text
            ['\uF708'] = "D6 6 1.1 D12 6 1.6 D18 6 1.1 D6 12 1.6 D12 12 2.3 D18 12 1.6 D6 18 1.1 D12 18 1.6 D18 18 1.1",                // Blur
            ['\uF709'] = "M12.5 5 H5.5 Q4 5 4 6.5 V18 Q4 19.5 5.5 19.5 H18 Q19.5 19.5 19.5 18 V11.5 M4 16 L8.5 11.5 L14 17 M12.5 15.5 L14.5 13.5 L19.5 18 M18 2.8 V9.2 M14.8 6 H21.2",   // Add picture
            ['\uF70A'] = "O12 12 8 M12 4 V20 M12 8 H18.6 M12 12 H20 M12 16 H18.6",                                                    // Opacity
            ['\uF70B'] = "M5.5 19 V11.5 Q5.5 5.5 11.5 5.5 H19",                                                                       // Round corners
            ['\uF70C'] = "M12 15.5 V4.5 M7 9.5 L12 4.5 L17 9.5 M5 19.5 H19",                                                          // Forward
            ['\uF70D'] = "M12 8.5 V19.5 M7 14.5 L12 19.5 L17 14.5 M5 4.5 H19",                                                        // Back
            ['\uF70E'] = "M8.5 10 Q8.5 8.5 10 8.5 H18 Q19.5 8.5 19.5 10 V18.5 Q19.5 20 18 20 H10 Q8.5 20 8.5 18.5 Z M15.5 8.5 V5.5 Q15.5 4 14 4 H6 Q4.5 4 4.5 5.5 V14 Q4.5 15.5 6 15.5 H8.5 M14 11.5 V17 M11.25 14.25 H16.75",   // Duplicate
            ['\uF70F'] = "M16 5 L20 9 L16 13 M20 9 H9.5 Q4 9 4 14.25 Q4 19.5 9.5 19.5 H15",                                           // Redo
            ['\uF710'] = "M10.5 13.5 H4 V20 H10.5 Z M4 9.5 V5.5 Q4 4 5.5 4 H18.5 Q20 4 20 5.5 V18.5 Q20 20 18.5 20 H14.5 M12.5 11.5 L16.5 7.5 M13 7.5 H16.5 V11",        // Upscale
            // the video editor's (VideoGlyphs)
            ['\uF711'] = "M5 19 L6 14.5 L15.5 5 Q16.5 4 17.5 5 L19 6.5 Q20 7.5 19 8.5 L9.5 18 Z M13.5 7 L17 10.5",
            ['\uF712'] = "M5.6 17.5 A8 8 0 1 1 18.4 17.5 M12 13 L15.8 9 D12 13 1.4",
            ['\uF713'] = "M10 14 L4.5 19.5 M4.5 14.5 V19.5 H9.5 M14 10 L19.5 4.5 M14.5 4.5 H19.5 V9.5",
            ['\uF714'] = "M4 9.5 H7.5 L12 5.5 V18.5 L7.5 14.5 H4 Z M15.5 9 Q17.5 12 15.5 15 M18 7 Q21.5 12 18 17",
            ['\uF715'] = "M4 9.5 H7.5 L12 5.5 V18.5 L7.5 14.5 H4 Z M15.5 9.5 L20.5 14.5 M20.5 9.5 L15.5 14.5",
            ['\uE8EA'] = "M8.5 3 H15.5 Q17.5 3 17.5 5 V19 Q17.5 21 15.5 21 H8.5 Q6.5 21 6.5 19 V5 Q6.5 3 8.5 3 Z M10.8 18 H13.2",                // Phone
            ['\uE72B'] = "M19.5 12 H5 M11 6 L5 12 L11 18",                                                                         // Back
            ['\uE72A'] = "M4.5 12 H19 M13 6 L19 12 L13 18",                                                                        // Forward
            ['\uE921'] = "M6 12 H18",                                                                                              // Minimize
            ['\uE739'] = "M6.5 8 Q6.5 6.5 8 6.5 H16 Q17.5 6.5 17.5 8 V16 Q17.5 17.5 16 17.5 H8 Q6.5 17.5 6.5 16 Z",                 // Maximize
            ['\uE923'] = "M6 10.5 Q6 9 7.5 9 H13.5 Q15 9 15 10.5 V16.5 Q15 18 13.5 18 H7.5 Q6 18 6 16.5 Z M9 6 H16 Q18 6 18 8 V15",   // Restore
            ['\uE708'] = "M20 14.2 A8.6 8.6 0 1 1 9.8 4 A6.8 6.8 0 0 0 20 14.2 Z",                                                     // Moon (when done)
            ['\uECA5'] = "M4.5 4.5 H10.5 V10.5 H4.5 Z M13.5 4.5 H19.5 V10.5 H13.5 Z M4.5 13.5 H10.5 V19.5 H4.5 Z M13.5 13.5 H19.5 V19.5 H13.5 Z",   // Tiles (view)
            ['\uE922'] = "M4.5 6 Q4.5 4.5 6 4.5 H18 Q19.5 4.5 19.5 6 V18 Q19.5 19.5 18 19.5 H6 Q4.5 19.5 4.5 18 Z",                         // One big square (large icons)
            ['\uE90F'] = "M4.5 9.5 Q4.5 8 6 8 H18 Q19.5 8 19.5 9.5 V17.5 Q19.5 19 18 19 H6 Q4.5 19 4.5 17.5 Z M9 8 V6.5 Q9 5 10.5 5 H13.5 Q15 5 15 6.5 V8 M4.5 13 H10 M14 13 H19.5 M10 11.5 H14 V14.5 H10 Z",   // a toolbox (Manage)
            ['\uE70D'] = "M6 9.5 L12 15.5 L18 9.5",                                                                                 // Chevron down (a list opens under it)
            [''] = "M12 5 V19 M5 12 H19",                                                                                       // Add
            [''] = "M5 12 H19",                                                                                      // Minus (stepper buttons)
            [''] = "F:M7 5 H10 V19 H7 Z M14 5 H17 V19 H14 Z",                                                                   // Pause
            [''] = "F:M7.5 4.8 L19 12 L7.5 19.2 Z",                                                                             // Play
            [''] = "M4 12 H19 M13.5 6.5 L19 12 L13.5 17.5",                                                                     // Move
            ['\uE734'] = "M12 3.5 L14.6 9 L20.6 9.8 L16.2 14 L17.3 20 L12 17.1 L6.7 20 L7.8 14 L3.4 9.8 L9.4 9 Z",   // Star
            ['\uE735'] = "F:M12 3.5 L14.6 9 L20.6 9.8 L16.2 14 L17.3 20 L12 17.1 L6.7 20 L7.8 14 L3.4 9.8 L9.4 9 Z",   // Star, filled
            [''] = "M8.5 10 Q8.5 8.5 10 8.5 H18 Q19.5 8.5 19.5 10 V18.5 Q19.5 20 18 20 H10 Q8.5 20 8.5 18.5 Z M15.5 8.5 V5.5 Q15.5 4 14 4 H6 Q4.5 4 4.5 5.5 V14 Q4.5 15.5 6 15.5 H8.5",   // Copy
            [''] = "O12 12 8.5 M12 11 V16.5 D12 7.9 1.1",                                                                      // Info
            [''] = "M6 11 H18 V20 H6 Z M8.5 11 V8 Q8.5 4.5 12 4.5 Q15.5 4.5 15.5 8 V11",                                        // Lock (never)
            [''] = "M4.5 19.5 L5.3 15.7 L15.8 5.2 Q17 4 18.2 5.2 L18.8 5.8 Q20 7 18.8 8.2 L8.3 18.7 Z M14 7 L17 10",           // Edit
            [''] = "M5 12.5 L9.8 17.2 L19 7",                                                                                   // Check
            [''] = "M7.5 18.5 Q3.5 18.5 3.5 14.75 Q3.5 11.2 7.2 11 Q8 6 12.5 6 Q17 6 17.8 10.5 Q20.5 11 20.5 14.75 Q20.5 18.5 16.5 18.5 Z",   // Cloud
            [''] = "M10 14 L14 10 M8.8 11.4 L6.8 13.4 Q4.4 15.8 6.8 18.2 Q9.2 20.6 11.6 18.2 L13.6 16.2 M10.4 7.8 L12.4 5.8 Q14.8 3.4 17.2 5.8 Q19.6 8.2 17.2 10.6 L15.2 12.6",   // Link
            [''] = "M19.5 4.5 V9.5 H14.5 M19.1 9.5 A7.6 7.6 0 1 0 19.6 13.5",                                                   // Try again
            [''] = "M12 20 V5 M6.5 10.5 L12 5 L17.5 10.5",                                                                      // Up (start next)
            [''] = "M5 17.5 A8 8 0 1 1 19 17.5 M12 13.5 L15.8 9 D12 13.5 1.4",                                                  // Speed
            [''] = "M12 4 L21 19.5 H3 Z M12 10 V14 D12 16.7 1.1",                                                              // Warning
            [''] = "M4 6 L5.5 7.5 L8 5 M4 12 L5.5 13.5 L8 11 M4 18 L5.5 19.5 L8 17 M11 6.3 H20 M11 12.3 H20 M11 18.3 H20",       // Pick files
            [''] = "M12 3.5 L20 7.5 V16.5 L12 20.5 L4 16.5 V7.5 Z M4 7.5 L12 11.5 L20 7.5 M12 11.5 V20.5 M8 5.5 L16 9.5",        // Package (unpack, installers)
            [''] = "M12 3.5 Q20.5 3.5 20.5 11 Q20.5 15 16.5 15 H14.5 Q13 15 13 16.5 Q13 17.3 13.6 18 Q14.2 18.8 13.6 19.6 Q13 20.5 12 20.5 Q3.5 20.5 3.5 12 Q3.5 3.5 12 3.5 Z D8 10.5 1.2 D11 7.2 1.2 D15.3 7.8 1.2",   // Colour (logos)
            [''] = "O12 8.5 3.8 M4.5 20 Q4.5 14.5 12 14.5 Q19.5 14.5 19.5 20",                                                 // Person (PFPs)
            [''] = "M3.5 7 Q3.5 5.5 5 5.5 H14 Q15.5 5.5 15.5 7 V17 Q15.5 18.5 14 18.5 H5 Q3.5 18.5 3.5 17 Z M15.5 10 L20.5 7 V17 L15.5 14",   // Video
            [''] = "M9 18 V5.5 L19.5 3.5 V16 O6.75 18 2.25 O17.25 16 2.25",                                                    // Audio
            [''] = "M6 3.5 H14 L19 8.5 V20.5 H6 Z M13.5 3.5 V9 H19 M9 13 H16 M9 16.5 H16",                                      // Document
            [''] = "M6 3.5 H14 L19 8.5 V20.5 H6 Z M13.5 3.5 V9 H19",                                                           // Page
            [''] = "M4 9.5 H7.5 L12 5.5 V18.5 L7.5 14.5 H4 Z M15.5 9 Q17.5 12 15.5 15 M18 6.5 Q22 12 18 17.5",                  // Volume
            [''] = "M4 9.5 H7.5 L12 5.5 V18.5 L7.5 14.5 H4 Z M15.5 9.5 L20 14 M20 9.5 L15.5 14",                                // Muted
            [''] = "M4 7 H20 M4 12 H20 M4 17 H20",                                                                             // Menu (fold the sidebar)
            ['\uE8AB'] = "M4 8.5 H18 M14.5 5 L18 8.5 L14.5 12 M20 15.5 H6 M9.5 12 L6 15.5 L9.5 19",                                    // Switch (convert)
            ['\uE8C6'] = "O6 17.5 2.8 O18 17.5 2.8 M8 15.5 L17.5 4 M16 15.5 L6.5 4",                                          // Cut
            ['\uE8AC'] = "M4 8 Q4 6.5 5.5 6.5 H11 M15 6.5 H18.5 Q20 6.5 20 8 V16 Q20 17.5 18.5 17.5 H15 M11 17.5 H5.5 Q4 17.5 4 16 V8 M13 4 V20 M11 4 H15 M11 20 H15",   // Rename
            // Smart groups
            ['\uE7BE'] = "M12 5 L21.5 9.5 L12 14 L2.5 9.5 Z M6.5 11.6 V16 Q12 19.6 17.5 16 V11.6 M21.5 9.5 V15",                       // Graduation cap (a class)
            ['\uE7BF'] = "M3 4.5 H5.5 L7.6 15 H18 L20 7.5 H6.2 O9 18.8 1.3 O16.6 18.8 1.3",                                          // Cart (receipts)
            // Setup's own
            ['\uE898'] = "M12 15.5 V4.5 M7 9.5 L12 4.5 L17 9.5 M4.5 19.5 H19.5",                                                       // Update
            ['\uF720'] = "M13.5 3.5 L5.5 13.5 H11.5 L10.5 20.5 L18.5 10.5 H12.5 Z",                                              // Bolt
            ['\uF721'] = "M12 4 Q17 4 17 9.5 V13.5 L19 17 H5 L7 13.5 V9.5 Q7 4 12 4 Z M10 19.5 Q12 21 14 19.5",                 // Bell
            ['\uF722'] = "O12 12 8.5 M3.5 12 H20.5 M12 3.5 C7 8 7 16 12 20.5 M12 3.5 C17 8 17 16 12 20.5",                       // Globe
            ['\uF723'] = "O8.5 8.5 4.5 M11.7 11.7 L20 20 M17 17 L19.5 14.5",                                                   // Key
            ['\uF724'] = "M5.5 4.5 H10 V12 Q10 14 12 14 Q14 14 14 12 V4.5 H18.5 V12 Q18.5 18.5 12 18.5 Q5.5 18.5 5.5 12 Z M5.5 8.5 H10 M14 8.5 H18.5",   // Magnet
            ['\uF725'] = "M4 6 Q4 4.5 5.5 4.5 H18.5 Q20 4.5 20 6 V15 Q20 16.5 18.5 16.5 H11 L6.5 20.5 V16.5 H5.5 Q4 16.5 4 15 Z",   // Chat
            ['\uF726'] = "M4 13 L6.5 5.5 H17.5 L20 13 V18.5 H4 Z M4 13 H8.5 Q9 16 12 16 Q15 16 15.5 13 H20",                     // Tray
            ['\uF727'] = "M4 6.5 L11 5.3 V11.5 H4 Z M12.5 5 L20 3.8 V11.5 H12.5 Z M4 13 H11 V19 L4 17.8 Z M12.5 13 H20 V20.5 L12.5 19.3 Z",   // Windows
            ['\uF728'] = "M4.5 5 H19.5 V19 H4.5 Z M8.5 5 V19 M15.5 5 V19",                                                     // Film
            ['\uF729'] = "M4.5 4.5 V9.5 H9.5 M4.9 9.5 A7.6 7.6 0 1 1 4.4 13.5",                                                // Back to how it was
        };

        static readonly Dictionary<char, (GraphicsPath stroke, GraphicsPath fill)> cache = new Dictionary<char, (GraphicsPath, GraphicsPath)>();

        public static bool Has(string glyph) => !string.IsNullOrEmpty(glyph) && glyph.Length == 1 && Paths.ContainsKey(glyph[0]);

        // draws the icon "size" pixels square, centred in box
        public static void Draw(Graphics g, string glyph, RectangleF box, Color color, float size) => Draw(g, glyph, box, color, size, 0.068f, 1.15f);
        // weight: the line width as a share of the size; least: the thinnest line in pixels (thin lines look broken on a low DPI screen)
        public static void Draw(Graphics g, string glyph, RectangleF box, Color color, float size, float weight, float least)
        {
            if (!Has(glyph) || size < 4) return;
            var (stroke, fill) = Get(glyph[0]);
            var pen = GlassPen.Of(g);
            if (pen != null)
            {
                float n = (float)Math.Ceiling(size) + 4;
                pen.Via(g, q => q.Mask(glyph + weight + "/" + least + "/" + size, new RectangleF((float)Math.Round(box.X + (box.Width - size) / 2f) - 2, (float)Math.Round(box.Y + (box.Height - size) / 2f) - 2, n, n), color,
                    m => Draw(m, glyph, new RectangleF(2, 2, size, size), Color.White, size, weight, least)));
                return;
            }
            var keepS = g.SmoothingMode; var keepP = g.PixelOffsetMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            var st = g.Save();
            try
            {
                float k = size / 24f;
                // whole pixels for the top left, so straight lines land crisply
                float x = (float)Math.Round(box.X + (box.Width - size) / 2f), y = (float)Math.Round(box.Y + (box.Height - size) / 2f);
                g.TranslateTransform(x, y);
                g.ScaleTransform(k, k);
                if (fill != null) using (var b = new SolidBrush(color)) g.FillPath(b, fill);
                if (stroke != null)
                    using (var p = new Pen(color, Math.Max(least, size * weight) / k) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        g.DrawPath(p, stroke);
            }
            finally { g.Restore(st); g.SmoothingMode = keepS; g.PixelOffsetMode = keepP; }
        }

        // a drop-in for Ux.Text(g, glyph, iconFont, r, color, Ux.C): the drawing when there is one, else the font
        public static void Glyph(Graphics g, string glyph, Font f, Rectangle r, Color color)
        {
            if (Has(glyph)) { Draw(g, glyph, r, color, EmPixels(g, f)); return; }
            Ux.Text(g, glyph, f, r, color, Ux.C);
        }

        public static float EmPixels(Graphics g, Font f) => f.Unit == GraphicsUnit.Pixel ? f.Size : f.SizeInPoints * g.DpiY / 72f * 1.08f;

        static (GraphicsPath, GraphicsPath) Get(char c)
        {
            lock (cache)
            {
                if (cache.TryGetValue(c, out var hit)) return hit;
                string d = Paths[c];
                bool filled = d.StartsWith("F:");
                var (main, dots) = Parse(filled ? d.Substring(2) : d);
                GraphicsPath stroke = filled ? null : main, fill = filled ? main : null;
                if (dots.PointCount > 0) { if (fill == null) fill = dots; else fill.AddPath(dots, false); }
                else dots.Dispose();
                var v = (stroke, fill);
                cache[c] = v;
                return v;
            }
        }

        // the small path language above; returns the outline (or fill) and any filled dots
        public static (GraphicsPath main, GraphicsPath dots) Parse(string d)
        {
            var p = new GraphicsPath(FillMode.Winding);
            var dots = new GraphicsPath(FillMode.Winding);
            var t = d.Replace(",", " ").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int i = 0;
            PointF cur = PointF.Empty, start = PointF.Empty;
            bool open = false;
            float N() => float.Parse(t[i++], CultureInfo.InvariantCulture);
            while (i < t.Length)
            {
                string tok = t[i++];
                char cmd = tok[0];
                if (tok.Length > 1) { i--; t[i] = tok.Substring(1); }   // "M3" written without a space
                switch (cmd)
                {
                    case 'M': p.StartFigure(); cur = start = new PointF(N(), N()); open = true; break;
                    case 'L': { var n = new PointF(N(), N()); p.AddLine(cur, n); cur = n; break; }
                    case 'H': { var n = new PointF(N(), cur.Y); p.AddLine(cur, n); cur = n; break; }
                    case 'V': { var n = new PointF(cur.X, N()); p.AddLine(cur, n); cur = n; break; }
                    case 'Q':
                        {
                            var q = new PointF(N(), N()); var n = new PointF(N(), N());
                            p.AddBezier(cur, new PointF(cur.X + 2f / 3 * (q.X - cur.X), cur.Y + 2f / 3 * (q.Y - cur.Y)), new PointF(n.X + 2f / 3 * (q.X - n.X), n.Y + 2f / 3 * (q.Y - n.Y)), n);
                            cur = n; break;
                        }
                    case 'C': { var a = new PointF(N(), N()); var b = new PointF(N(), N()); var n = new PointF(N(), N()); p.AddBezier(cur, a, b, n); cur = n; break; }
                    case 'A':
                        {
                            float rx = N(), ry = N(), rot = N(); bool large = N() != 0, sweep = N() != 0; var n = new PointF(N(), N());
                            Arc(p, cur, n, rx, ry, rot, large, sweep); cur = n; break;
                        }
                    case 'Z': if (open) { p.CloseFigure(); cur = start; open = false; } break;
                    case 'O': { float cx = N(), cy = N(), r = N(); p.StartFigure(); p.AddEllipse(cx - r, cy - r, 2 * r, 2 * r); open = false; break; }
                    case 'D': { float cx = N(), cy = N(), r = N(); dots.AddEllipse(cx - r, cy - r, 2 * r, 2 * r); break; }
                    case 'G':
                        {
                            float cx = N(), cy = N(), ri = N(), ro = N(); int teeth = (int)N();
                            var pts = new List<PointF>();
                            for (int k = 0; k < teeth; k++)
                            {
                                double a0 = (k - 0.5) * 2 * Math.PI / teeth;
                                double step = 2 * Math.PI / teeth;
                                foreach (var (frac, rad) in new[] { (0.0, ri), (0.18, ro), (0.5, ro), (0.68, ri) })
                                {
                                    double a = a0 + step * (0.16 + frac * 0.95);
                                    pts.Add(new PointF(cx + (float)(Math.Cos(a) * rad), cy + (float)(Math.Sin(a) * rad)));
                                }
                            }
                            p.StartFigure(); p.AddPolygon(pts.ToArray()); open = false; break;
                        }
                    default: throw new FormatException("icon path: " + tok);
                }
            }
            return (p, dots);
        }

        // SVG's arc (end point form) as Béziers
        static void Arc(GraphicsPath p, PointF a, PointF b, float rx, float ry, float rotDeg, bool large, bool sweep)
        {
            if (rx == 0 || ry == 0) { p.AddLine(a, b); return; }
            double phi = rotDeg * Math.PI / 180, cos = Math.Cos(phi), sin = Math.Sin(phi);
            double dx = (a.X - b.X) / 2.0, dy = (a.Y - b.Y) / 2.0;
            double x1 = cos * dx + sin * dy, y1 = -sin * dx + cos * dy;
            double rxs = rx * rx, rys = ry * ry, l = x1 * x1 / rxs + y1 * y1 / rys;
            if (l > 1) { double sq = Math.Sqrt(l); rx = (float)(rx * sq); ry = (float)(ry * sq); rxs = rx * rx; rys = ry * ry; }
            double num = rxs * rys - rxs * y1 * y1 - rys * x1 * x1, den = rxs * y1 * y1 + rys * x1 * x1;
            double co = Math.Sqrt(Math.Max(0, num / den)) * (large == sweep ? -1 : 1);
            double cxp = co * rx * y1 / ry, cyp = -co * ry * x1 / rx;
            double cx = cos * cxp - sin * cyp + (a.X + b.X) / 2.0, cy = sin * cxp + cos * cyp + (a.Y + b.Y) / 2.0;
            double Ang(double ux, double uy, double vx, double vy) { double d = Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy); return d; }
            double t1 = Ang(1, 0, (x1 - cxp) / rx, (y1 - cyp) / ry);
            double dt = Ang((x1 - cxp) / rx, (y1 - cyp) / ry, (-x1 - cxp) / rx, (-y1 - cyp) / ry);
            if (!sweep && dt > 0) dt -= 2 * Math.PI; else if (sweep && dt < 0) dt += 2 * Math.PI;
            int segs = (int)Math.Ceiling(Math.Abs(dt) / (Math.PI / 2));
            double seg = dt / segs, kk = 4.0 / 3 * Math.Tan(seg / 4);
            double tt = t1;
            var from = a;
            for (int s = 0; s < segs; s++)
            {
                double t2 = tt + seg;
                // control points written out in the circle's own frame
                var q1 = Frame(cx, cy, cos, sin, rx * (Math.Cos(tt) - kk * Math.Sin(tt)), ry * (Math.Sin(tt) + kk * Math.Cos(tt)));
                var q2 = Frame(cx, cy, cos, sin, rx * (Math.Cos(t2) + kk * Math.Sin(t2)), ry * (Math.Sin(t2) - kk * Math.Cos(t2)));
                var to = s == segs - 1 ? b : Frame(cx, cy, cos, sin, rx * Math.Cos(t2), ry * Math.Sin(t2));
                p.AddBezier(from, q1, q2, to);
                from = to; tt = t2;
            }
        }
        static PointF Frame(double cx, double cy, double cos, double sin, double x, double y) => new PointF((float)(cx + cos * x - sin * y), (float)(cy + sin * x + cos * y));
    }
}
