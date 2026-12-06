using System;
using Avalonia.Media.Fonts;

namespace ArgonRemoteControl;

/// <summary>Встроенная коллекция фирменного шрифта 5ka Sans Design.</summary>
public sealed class FiveKaFontCollection : EmbeddedFontCollection
{
    public FiveKaFontCollection()
        : base(
            new Uri("fonts:FiveKa", UriKind.Absolute),
            new Uri("avares://ArgonRemoteControl/Assets/Fonts", UriKind.Absolute))
    {
    }
}
