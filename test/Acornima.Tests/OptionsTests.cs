using System;
using System.Reflection;
using Acornima.Jsx;
using TUnit.Core;
using Xunit;

namespace Acornima.Tests;

public partial class OptionsTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public void TokenizerOptions_CopyConstructorShouldCopyAllProperties(bool isJsx)
    {
        var defaultOptions = isJsx ? JsxTokenizerOptions.Default : TokenizerOptions.Default;
        var options = SetupTokenizerOptions(defaultOptions, out var fields);

        var optionsCopy = (TokenizerOptions)Activator.CreateInstance(defaultOptions.GetType(), BindingFlags.Instance | BindingFlags.NonPublic, null, [options], null)!;

        foreach (var field in fields)
        {
            Assert.True(Equals(field.GetValue(options), field.GetValue(optionsCopy)), $"Option '{field.Name}' ({field.FieldType}) seems to be not copied.");
        }

        Assert.Equal(options, optionsCopy); // assert value-equality semantics as options are records
        Assert.NotSame(options, optionsCopy);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public void ParserOptions_CopyConstructorShouldCopyAllProperties(bool isJsx)
    {
        var (defaultOptions, defaultTokenizerOptions) = isJsx
            ? (JsxParserOptions.Default, JsxTokenizerOptions.Default)
            : (ParserOptions.Default, TokenizerOptions.Default);
        var options = SetupParserOptions(defaultOptions, defaultTokenizerOptions, out var fields);

        var optionsCopy = (ParserOptions)Activator.CreateInstance(defaultOptions.GetType(), BindingFlags.Instance | BindingFlags.NonPublic, null, [options], null)!;

        foreach (var field in fields)
        {
            Assert.True(Equals(field.GetValue(options), field.GetValue(optionsCopy)), $"Field '{field.Name}' ({field.FieldType}) is not copied.");
        }

        Assert.Equal(options, optionsCopy); // assert value-equality semantics as options are records
        Assert.NotSame(options, optionsCopy);

        var tokenizerOptions = options.GetTokenizerOptions();
        var tokenizerOptionsCopy = optionsCopy.GetTokenizerOptions();
        Assert.Equal(tokenizerOptions, tokenizerOptionsCopy);
        Assert.NotSame(tokenizerOptions, tokenizerOptionsCopy);
    }

    private static TokenizerOptions SetupTokenizerOptions(TokenizerOptions defaultOptions, out FieldInfo[] fields)
    {
        var optionsType = defaultOptions.GetType();
        var options = (TokenizerOptions)Activator.CreateInstance(optionsType)!;
        fields = optionsType.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        foreach (var field in fields)
        {
            if (field.FieldType.IsValueType)
            {
                if (field.FieldType.IsEnum)
                {
                    if (field.FieldType == typeof(EcmaVersion))
                    {
                        field.SetValue(options, EcmaVersion.ES5);
                        continue;
                    }
                    else if (field.FieldType == typeof(ExperimentalESFeatures))
                    {
                        field.SetValue(options, ExperimentalESFeatures.All);
                        continue;
                    }
#pragma warning disable CS0618 // Type or member is obsolete
                    else if (field.FieldType == typeof(RegExpParseMode))
                    {
                        field.SetValue(options, RegExpParseMode.Skip);
                        continue;
                    }
#pragma warning restore CS0618 // Type or member is obsolete
                }
                else
                {
                    if (field.FieldType == typeof(bool))
                    {
                        field.SetValue(options, !(bool)field.GetValue(defaultOptions)!);
                        continue;
                    }
                    else if (field.FieldType == typeof(bool?))
                    {
                        field.SetValue(options, field.GetValue(defaultOptions) is bool value ? !value : true);
                        continue;
                    }
                    else if (field.FieldType == typeof(TimeSpan))
                    {
                        field.SetValue(options, (TimeSpan)field.GetValue(defaultOptions)! + TimeSpan.FromSeconds(1));
                        continue;
                    }
                }
            }
            else if (field.FieldType.IsSubclassOf(typeof(Delegate)))
            {
                if (field.FieldType == typeof(OnTokenHandler))
                {
                    field.SetValue(options, new OnTokenHandler(delegate { }));
                    continue;
                }
                else if (field.FieldType == typeof(OnCommentHandler))
                {
                    field.SetValue(options, new OnCommentHandler(delegate { }));
                    continue;
                }
                else if (field.FieldType == typeof(OnRegExpHandler))
                {
                    field.SetValue(options, new OnRegExpHandler(delegate { return default; }));
                    continue;
                }
            }
            else if (field.FieldType == typeof(ParseErrorHandler))
            {
                field.SetValue(options, new ParseErrorCollector());
                continue;
            }

            throw new NotImplementedException($"Field '{field.Name}' ({field.FieldType}) is not handled.");
        }

        return options;
    }

    private static ParserOptions SetupParserOptions(ParserOptions defaultOptions, TokenizerOptions defaultTokenizerOptions, out FieldInfo[] fields)
    {
        var options = (ParserOptions)Activator.CreateInstance(defaultOptions.GetType())!;
        fields = typeof(ParserOptions).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        foreach (var field in fields)
        {
            if (field.FieldType.IsValueType)
            {
                if (field.FieldType.IsEnum)
                {
                    if (field.FieldType == typeof(AllowReservedOption))
                    {
                        field.SetValue(options, AllowReservedOption.Yes);
                        continue;
                    }
                }
                else
                {
                    if (field.FieldType == typeof(bool))
                    {
                        field.SetValue(options, !(bool)field.GetValue(ParserOptions.Default)!);
                        continue;
                    }
                }
            }
            else if (field.FieldType.IsSubclassOf(typeof(Delegate)))
            {
                if (field.FieldType == typeof(OnInsertedSemicolonHandler))
                {
                    field.SetValue(options, new OnInsertedSemicolonHandler(delegate { }));
                    continue;
                }
                else if (field.FieldType == typeof(OnTrailingCommaHandler))
                {
                    field.SetValue(options, new OnTrailingCommaHandler(delegate { }));
                    continue;
                }
                else if (field.FieldType == typeof(OnNodeHandler))
                {
                    field.SetValue(options, new OnNodeHandler(delegate { }));
                    continue;
                }
            }
            else if (field.FieldType == typeof(TokenizerOptions))
            {
                field.SetValue(options, SetupTokenizerOptions(defaultTokenizerOptions, out _));
                continue;
            }

            throw new NotImplementedException($"Field '{field.Name}' ({field.FieldType}) is not handled.");
        }

        return options;
    }
}
