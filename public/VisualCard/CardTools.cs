//
// VisualCard  Copyright (C) 2021-2025  Aptivi
//
// This file is part of VisualCard
//
// VisualCard is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// VisualCard is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY, without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.
//

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Textify.General;
using VisualCard.Common.Diagnostics;
using VisualCard.Common.Parsers;
using VisualCard.Common.Parsers.Arguments;
using VisualCard.Languages;
using VisualCard.Parsers;
using VisualCard.Parts;

namespace VisualCard
{
    /// <summary>
    /// Module for VCard management
    /// </summary>
    public static class CardTools
    {
        /// <summary>
        /// ISO 9070 Formal Public Identifier (FPI) for clipboard format type
        /// </summary>
        public const string FPI = "+//ISBN 1-887687-00-9::versit::PDI//vCard";

        /// <summary>
        /// Gets the list of parsers for single/multiple contacts from the string
        /// </summary>
        /// <param name="cardText">Contacts text</param>
        /// <returns>List of contact parsers for single or multiple contacts</returns>
        public static Card[] GetCardsFromString(string cardText)
        {
            // Open the stream to parse multiple contact versions (required to parse more than one contact)
            MemoryStream CardFs = new(Encoding.Default.GetBytes(cardText));
            StreamReader CardReader = new(CardFs);
            return GetCards(CardReader);
        }

        /// <summary>
        /// Gets the list of parsers for single/multiple contacts from the path
        /// </summary>
        /// <param name="Path">Path to the contacts file</param>
        /// <returns>List of contact parsers for single or multiple contacts</returns>
        public static Card[] GetCards(string Path)
        {
            // Open the stream to parse multiple contact versions (required to parse more than one contact)
            FileStream CardFs = new(Path, FileMode.Open, FileAccess.Read);
            StreamReader CardReader = new(CardFs);
            return GetCards(CardReader);
        }

        /// <summary>
        /// Gets the list of parsers for single/multiple contacts from the stream
        /// </summary>
        /// <param name="stream">Stream containing the contacts</param>
        /// <returns>List of contact parsers for single or multiple contacts</returns>
        public static Card[] GetCards(StreamReader stream)
        {
            // Variables and flags
            List<VcardParser> FinalParsers = [];
            List<Card> FinalCards = [];
            bool BeginSpotted = false;
            bool VersionSpotted = false;
            bool EndSpotted = false;

            // Parse the lines of the card file
            string CardLine;
            Version CardVersion = new();
            List<Card> nestedCards = [];
            Dictionary<int, Card> agentCards = [];
            List<(int, string)> lines = [];
            bool nested = false;
            bool versionDirect = false;
            int lineNumber = 0;
            int agentLine = 0;
            StringBuilder agentBuilder = new();
            while (!stream.EndOfStream)
            {
                bool append = false;

                // Read the line
                CardLine = stream.ReadLine();
                lineNumber++;

                // Check to see if we need to add an agent
                if (agentLine > 0)
                {
                    if (CardLine.StartsWith("\t") || CardLine.StartsWith(" "))
                    {
                        agentBuilder.Append(CardLine.Substring(1));
                        continue;
                    }
                    if (agentBuilder.Length > 0)
                    {
                        string agentText = Regex.Replace(agentBuilder.ToString(), @"\\(\\|n|N)", (match) => match.Groups[1].Value == @"\" ? @"\" : "\n");
                        agentCards[agentLine] = GetCardsFromString(agentText)[0];
                        agentBuilder.Clear();
                        agentLine = 0;
                    }
                }

                // Get the property info
                string prefix = "";
                string value = CardLine;
                if (!CardLine.StartsWith("\t") && !CardLine.StartsWith(" ") && !string.IsNullOrWhiteSpace(CardLine))
                {
                    try
                    {
                        var prop = new PropertyInfo(CardLine);
                        if (prop.CanContinueMultiline)
                            CardLine = CardLine.Remove(CardLine.Length - 1, 1);
                        while (prop.CanContinueMultiline)
                        {
                            prop.rawValue.Remove(prop.rawValue.Length - 1, 1);
                            string nextLine = stream.ReadLine();
                            lineNumber++;
                            prop.rawValue.Append(nextLine);

                            // Add it to the current line for later processing
                            CardLine += nextLine;
                            if (CardLine[CardLine.Length - 1] == '=')
                                CardLine = CardLine.Remove(CardLine.Length - 1, 1);
                        }
                        prefix = prop.Prefix;
                        value = prop.Value;
                    }
                    catch (Exception ex)
                    {
                        LoggingTools.Warning(ex, "Line may not be valid: {0}", CardLine);
                        value = CardLine;
                    }
                }

                // Process the line for begin, version, and end specifiers
                if (string.IsNullOrEmpty(CardLine))
                    continue;
                else if (!prefix.EqualsNoCase(CommonConstants._beginSpecifier) &&
                         !prefix.EqualsNoCase(CommonConstants._versionSpecifier) &&
                         !prefix.EqualsNoCase(CommonConstants._endSpecifier))
                    append = true;
                else if (prefix.EqualsNoCase(CommonConstants._beginSpecifier) && nested)
                {
                    // We have a nested card!
                    StringBuilder nestedBuilder = new();
                    int nestLevel = 1;
                    nestedBuilder.AppendLine(CardLine);
                    while (!stream.EndOfStream)
                    {
                        CardLine = stream.ReadLine();
                        lineNumber++;
                        nestedBuilder.AppendLine(CardLine);

                        // Check to see if we need to increase or decrease the nest level
                        if (CardLine.Contains(CommonConstants._argumentDelimiter))
                        {
                            if (!CardLine.StartsWith("\t") && !CardLine.StartsWith(" "))
                            {
                                var prop = new PropertyInfo(CardLine);
                                prefix = prop.Prefix;
                                value = prop.Value;
                            }
                            if (prefix.EqualsNoCase(CommonConstants._beginSpecifier) && value.EqualsNoCase(VcardConstants._objectVCardSpecifier))
                                nestLevel++;
                            else if (prefix.EqualsNoCase(CommonConstants._endSpecifier) && value.EqualsNoCase(VcardConstants._objectVCardSpecifier))
                            {
                                if (nestLevel > 1)
                                {
                                    nestLevel--;
                                    continue;
                                }
                                else
                                    break;
                            }
                        }
                    }

                    // Get the cards from the nested card content
                    var nestedCardList = GetCardsFromString(nestedBuilder.ToString());
                    nestedCards.AddRange(nestedCardList);
                    continue;
                }
                if (append)
                {
                    lines.Add((lineNumber, CardLine));
                    bool isAgent = prefix.EqualsNoCase("AGENT") && (string.IsNullOrWhiteSpace(value) || value.StartsWithNoCase("BEGIN:VCARD"));
                    agentLine = isAgent ? lineNumber : 0;
                    if (isAgent)
                    {
                        agentBuilder.Append(value.Trim());
                        lines[lines.Count - 1] = (lineNumber, "AGENT:");
                    }
                }

                // All VCards must begin with BEGIN:VCARD
                if (!prefix.EqualsNoCase(CommonConstants._beginSpecifier) && !value.EqualsNoCase(VcardConstants._objectVCardSpecifier) && !BeginSpotted)
                    throw new InvalidDataException(LanguageTools.GetLocalized("VISUALCARD_TOOLS_EXCEPTION_INVALIDVCARDCONTACT"));
                else if (!BeginSpotted)
                {
                    BeginSpotted = true;
                    VersionSpotted = false;
                    EndSpotted = false;
                    nested = true;
                    versionDirect = true;
                    continue;
                }

                // Now that the beginning of the card tag is spotted, parse the version as we need to know how to select the appropriate parser.
                // vCard 4.0 and 5.0 cards are required to have their own version directly after the BEGIN:VCARD tag, but vCard 3.0 and 2.1 may
                // or may not place VERSION directly after the BEGIN:VCARD tag.
                if (prefix.EqualsNoCase(CommonConstants._versionSpecifier) &&
                    !value.EqualsNoCase("2.1") && !value.EqualsNoCase("3.0") &&
                    !value.EqualsNoCase("4.0") && !value.EqualsNoCase("5.0") &&
                    !VersionSpotted)
                    throw new InvalidDataException(LanguageTools.GetLocalized("VISUALCARD_TOOLS_EXCEPTION_INVALIDVCARDVERSION").FormatString(CardLine));
                else if (!VersionSpotted && prefix.EqualsNoCase(CommonConstants._versionSpecifier))
                {
                    VersionSpotted = true;
                    CardVersion = new(value);
                    
                    // Check to see if the vCard has VERSION directly after BEGIN:VCARD for 4.0 and 5.0
                    if (!versionDirect && (CardVersion.Major == 4 || CardVersion.Major == 5))
                        throw new InvalidDataException(LanguageTools.GetLocalized("VISUALCARD_TOOLS_EXCEPTION_VERSIONNOTFIRST").FormatString(CardVersion.Major, CommonConstants._versionSpecifier, VcardConstants._beginText));
                    continue;
                }
                if (!VersionSpotted)
                    versionDirect = false;

                // If the ending tag is spotted, reset everything.
                if (prefix.EqualsNoCase(CommonConstants._endSpecifier) && value.EqualsNoCase(VcardConstants._objectVCardSpecifier) && !EndSpotted)
                {
                    EndSpotted = true;
                    nested = false;

                    // Make a new parser instance
                    VcardParser CardParser = new([.. lines], CardVersion)
                    {
                        nestedCards = [.. nestedCards],
                        agentCards = new(agentCards),
                    };
                    FinalParsers.Add(CardParser);

                    // Clear the content in case we want to make a second contact
                    lines.Clear();
                    nestedCards.Clear();
                    agentCards.Clear();
                    BeginSpotted = false;
                    versionDirect = false;
                }
            }

            // Close the stream to avoid stuck file handle
            stream.Close();

            // Throw if the card ended prematurely
            if (!EndSpotted)
                throw new InvalidDataException(LanguageTools.GetLocalized("VISUALCARD_TOOLS_EXCEPTION_ENDEDPREMATURELY"));

            // Now, assuming that all cards and their parsers are valid, parse all of them
            foreach (var parser in FinalParsers)
            {
                var card = parser.Parse();
                FinalCards.Add(card);
            }
            return [.. FinalCards];
        }
    }
}
