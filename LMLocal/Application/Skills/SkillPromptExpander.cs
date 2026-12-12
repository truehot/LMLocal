using System;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;

namespace LMLocal.Application.Skills
{
    /// <summary>Turns a <c>/name task</c> prompt of the main chat into the skill text for the model.</summary>
    internal interface ISkillPromptExpander
    {
        /// <summary>Replaces the prompt of the context with the skill text and keeps the typed text and the skill name; other prompts are left as they are.</summary>
        void Expand(GenerateStreamContext context);
    }

    /// <summary>Reads the skills again before each call, so an edited SKILL.md is used without a restart.</summary>
    internal sealed class SkillPromptExpander : ISkillPromptExpander
    {
        private readonly ISkillCatalog _skillCatalog;

        public SkillPromptExpander(ISkillCatalog skillCatalog)
        {
            _skillCatalog = skillCatalog ?? throw new ArgumentNullException(nameof(skillCatalog));
        }

        /// <inheritdoc />
        public void Expand(GenerateStreamContext context)
        {
            string prompt = context?.Prompt;
            if (string.IsNullOrEmpty(prompt) || prompt[0] != '/')
                return;

            try
            {
                _skillCatalog.Refresh();

                SkillInvocationResult skill = SkillInvocation.Apply(prompt, _skillCatalog.GetSkills()?.Skills);
                if (skill == null)
                    return;

                context.Prompt = skill.ModelPrompt;
                context.DisplayText = skill.DisplayText;
                context.SkillName = skill.SkillName;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("Skills: cannot resolve the skill call", ex);
            }
        }
    }
}
