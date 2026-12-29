# Chapter scroll rail

Status: approved from the prototype `docs/prototypes/chapter-scrollbar.html`.

## Why
While scrolling a long book (Psalms), one bordered chip per chapter piles up into an unreadable column.

## Design
- One thin grey horizontal line per chapter beside the scrollbar. Unlabelled lines closer than 3 dip to the
  previous line are skipped.
- Grey chapter numbers with no border, at least 18 dip apart. Chapter 1 and the last chapter get first pick,
  then multiples of 50, 10, 5, then the rest. A numbered chapter has a longer line.
- A thumb pill pointing right shows the current chapter. It is painted over the numbers; none are hidden for it.
- The rail floats over the text with no painted track. Behind the lines and numbers is a curtain in the page
  colour, clear on the text side and nearly solid at the edge. Text margins are unchanged.
- Lines and numbers show only while dragging the thumb or panning fast (the existing trigger).
- Track, thumb and lines fade out together 1.5 s after the last use; nothing stays on screen. Desktop brings the
  rail back on any scroll or when the mouse is over the track; mobile on a tap or fast pan. A faded thumb takes
  no input.
- The thumb reads a "reading line" that slides from the top of the screen (start of book) to the bottom (end of
  book): thumb height on the track = how far through the book that line is. The thumb therefore reaches both
  ends and crosses each chapter line exactly when its number changes. Mid-book the number can differ from the
  chapter at the very top of the screen (accepted).
- Releasing a drag leaves the text so that the reading line matches where the thumb was released.
- Positions are paragraph-index based (only a few chapters are laid out at a time).

## Approaches
1. **One custom control that draws track, lines, numbers and thumb, hit-testable only on the track and thumb
   (picked).** One place for geometry; the wide thumb does not block taps on text or footnote chips beside it.
2. Keep the XAML `Border` + `Canvas`es and add more elements. Less new code, but the thumb sticks out of the
   12 dip track (not hit-testable there) and hundreds of child controls are rebuilt on each reveal.

## Non-goals
No change to text layout, so no `LayoutEngineVersion` bump. The debug minimap is untouched.
