namespace JustyBase.Models;

/// <param name="Data">Value or identifier inserted into the active SQL document.</param>
/// <param name="RawMode">True inserts the text verbatim; false formats it as a SQL literal.</param>
/// <param name="FocusEditor">True returns keyboard focus to the editor after the insert.</param>
public record GridDoubleClickArg(object Data, bool RawMode, bool FocusEditor = false);
