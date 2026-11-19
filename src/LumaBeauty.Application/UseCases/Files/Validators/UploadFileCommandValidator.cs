using FluentValidation;
using LumaBeauty.Application.Files;
using LumaBeauty.Application.Localization;
using LumaBeauty.Application.UseCases.Files.Commands.UploadFile;
using Microsoft.Extensions.Localization;

namespace LumaBeauty.Application.UseCases.Files.Validators;

/// <summary>
/// What can be known about an upload before its bytes are read: that a file was sent, that its declared type is one
/// this kind of file may have, and that its declared size is within the limit. What the bytes really are is the
/// handler's to judge once it has them.
/// <para>
/// The rules are one chain that stops at the first problem, so an empty request is told to choose a file rather than
/// that its (absent) type is wrong. Every message comes from the catalog in the language of the request, and every one
/// is reported on the <c>file</c> field, which is what the storefront and the administration pages read.
/// </para>
/// </summary>
public sealed class UploadFileCommandValidator : AbstractValidator<UploadFileCommand>
{
    public UploadFileCommandValidator(IStringLocalizer<ApplicationMessages> text)
    {
        RuleFor(command => command)
            .Cascade(CascadeMode.Stop)
            .Must(command => command.Content is not null && command.Length > 0)
                .WithMessage(command => text[FileMessages.Choose(command.Kind)].Value)
            .Must(command => FilePolicy.For(command.Kind).IsDeclaredAcceptable(command.ContentType))
                .WithMessage(command => text[FileMessages.Unsupported(command.Kind)].Value)
            .Must(command => command.Length <= FilePolicy.For(command.Kind).MaxBytes)
                .WithMessage(command => text[
                    FileMessages.TooLarge(command.Kind), FilePolicy.For(command.Kind).MaxMegabytes].Value)
            .OverridePropertyName("file");
    }
}
