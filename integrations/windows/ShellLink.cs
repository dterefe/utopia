using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;

namespace Utopia.Folio;

internal static class ShellLink
{
    // Only fixed routes constructed from Utopia IDs can enter a shortcut or IPC request.
    private const string Id=@"[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}";
    private static readonly Regex Allowed=new(
        $@"\A(?:/|/kb/{Id}/(?:library(?:\?src={Id})?|graph(?:\?entity={Id}(?:&focus={Id})?)?|review|ontology(?:\?kind=(?:class|relation)&id={Id})?|doc/{Id})|(?:fact|property):{Id}(?::{Id})?)\z",
        RegexOptions.CultureInvariant);
    internal static bool Valid(string s)=>s.Length<256 && Allowed.IsMatch(s);
}
