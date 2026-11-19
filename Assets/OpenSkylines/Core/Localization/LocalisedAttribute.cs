using System;

namespace OpenSkylines.Core.Localization
{
    /// <summary>
    /// Marks a string parameter, field or property that takes English text
    /// to be translated when it is shown, such as <c>Ui.Text(english)</c> or
    /// <c>HudTool.Name</c>. The string tools (DotNet/OpenSkylines.I18n) collect every
    /// literal passed to such a member into the translation template, and do
    /// not report it as hard-coded. The code that shows the value must
    /// translate it (<see cref="Translations.T(string)"/>), or the context
    /// given here with <see cref="Translations.TC(string, string)"/>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false)]
    public sealed class LocalisedAttribute : Attribute
    {
        public LocalisedAttribute()
        {
        }

        /// <param name="context">The msgctxt the text is shown with.</param>
        public LocalisedAttribute(string context) => Context = context;

        /// <summary>The msgctxt the text is shown with, or null.</summary>
        public string Context { get; }
    }
}
