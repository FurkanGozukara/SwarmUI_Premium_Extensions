using Newtonsoft.Json.Linq;
using SwarmUI.Media;
using SwarmUI.Text2Image;

namespace FurkanGozukara.SwarmExtensions.MiniMaxH3References;

/// <summary>Makes presets with an empty image, audio or video field (such as Init Image) work when their card is selected.
/// Direct Apply uses the empty value to clear a leftover file on the page. A selected card is applied by the server instead,
/// after the values of the page, and the core fails there: it reads the empty text as a file ("Value cannot be empty").
/// The server now takes an empty value as "nothing to set": a file the user added stays, and without one nothing is set.</summary>
public partial class MiniMaxH3ReferencesExtension
{
    /// <summary>A value no user can send, returned for an empty field while no file is set, so the core sets nothing.</summary>
    private const string EmptyMediaValue = "\0empty_media";

    /// <summary>The core type of an image, audio or video parameter, with the rule for an empty value added. Every other value is handled exactly as before.</summary>
    private static T2IParamType EmptyMediaParamType(string name, T2IParamInput input)
    {
        if (input is null || !T2IParamTypes.Types.TryGetValue(name, out T2IParamType type) || type.Clean is not null || type.IgnoreIf is not null
            || type.Type is not (T2IParamDataType.IMAGE or T2IParamDataType.AUDIO or T2IParamDataType.VIDEO))
        {
            return null;
        }
        return type with
        {
            IgnoreIf = EmptyMediaValue,
            Clean = (current, value) => value != "" ? value : current is null ? EmptyMediaValue : CurrentMediaValue(type, input)
        };
    }

    /// <summary>The file that is set now, in the form the core reads (data and source path), so setting it again changes nothing.</summary>
    private static string CurrentMediaValue(T2IParamType type, T2IParamInput input)
    {
        if (!input.TryGetRaw(type, out object current) || current is not MediaFile file)
        {
            return EmptyMediaValue;
        }
        return string.IsNullOrEmpty(file.SourceFilePath) ? file.AsDataString() : new JObject() { ["filename"] = file.SourceFilePath, ["data"] = file.AsDataString() }.ToString();
    }
}
