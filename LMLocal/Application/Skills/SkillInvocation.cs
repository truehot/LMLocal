using System;
using System.Collections.Generic;
using LMLocal.Application.Abstractions.Ports;

namespace LMLocal.Application.Skills
{
    /// <summary>A resolved skill call: the text for the model and what the user typed.</summary>
    internal sealed class SkillInvocationResult
    {
        /// <summary>Creates the result of a call.</summary>
        public SkillInvocationResult(string modelPrompt, string displayText, string skillName)
        {
            ModelPrompt = modelPrompt;
            DisplayText = displayText;
            SkillName = skillName;
        }

        /// <summary>Text that goes to the model instead of the prompt: the skill text, its folder and the task.</summary>
        public string ModelPrompt { get; }

        /// <summary>Text the user typed; the bubble, the session title and the history search show it instead of the skill text.</summary>
        public string DisplayText { get; }

        /// <summary>Name of the invoked skill, without the slash.</summary>
        public string SkillName { get; }
    }

    /// <summary>Resolves the <c>/name task</c> form of a prompt against the skills of the solution.</summary>
    internal static class SkillInvocation
    {
        /// <summary>Placeholder of the task inside the skill text.</summary>
        internal const string ArgumentsPlaceholder = "$ARGUMENTS";

        /// <summary>
        /// The skill and the text for the model when the prompt starts with the name of a skill, else null: a prompt
        /// that starts with a path or with an unknown name is left as it is.
        /// </summary>
        public static SkillInvocationResult Apply(string prompt, IReadOnlyList<SkillInfo> skills)
        {
            if (string.IsNullOrEmpty(prompt) || prompt[0] != '/' || skills == null || skills.Count == 0)
                return null;

            int end = 0;
            while (end < prompt.Length && !char.IsWhiteSpace(prompt[end]))
                end++;

            string name = prompt.Substring(1, end - 1);
            if (name.Length == 0 || name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0)
                return null;

            SkillInfo skill = null;
            foreach (var candidate in skills)
            {
                if (candidate != null && string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    skill = candidate;
                    break;
                }
            }

            if (skill == null)
                return null;

            string task = prompt.Substring(end).Trim();

            return new SkillInvocationResult(Compose(skill, task), prompt, skill.Name);
        }

        /// <summary>Text for the model: the skill name and folder, the skill text and the task, or the task in place of the placeholder.</summary>
        private static string Compose(SkillInfo skill, string task)
        {
            string body = (skill.Body ?? string.Empty).Trim();
            string text;

            if (body.IndexOf(ArgumentsPlaceholder, StringComparison.Ordinal) >= 0)
            {
                text = body.Replace(ArgumentsPlaceholder, task ?? string.Empty);
            }
            else if (string.IsNullOrEmpty(task))
            {
                text = body;
            }
            else
            {
                text = body.Length == 0 ? task : body + "\n\n" + task;
            }

            string header = $"Skill \"{skill.Name}\" (folder: {skill.Folder})";

            return string.IsNullOrEmpty(text) ? header : header + "\n\n" + text;
        }
    }
}
