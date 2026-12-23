using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Acornima.Ast;
using Acornima.Helpers;
using Acornima.Jsx;
using TUnit.Core;
using Xunit;

namespace Acornima.Tests;

public class AstToJavaScriptTests
{
    private static readonly CustomCompactJavaScriptTextWriterOptions s_customCompactWriterOptions = new();
    private static readonly KnRJavaScriptTextFormatterOptions s_formattingOptions = new()
    {
        Indent = "    ",
        KeepEmptyBlockBodyInLine = false,
        MultiLineObjectLiteralThreshold = 1
    };

    [Test]
    public void ToJavaScriptTest1()
    {
        var parser = new Parser();
        var program = parser.ParseScript(
            """
            if (true) { p(); }
            switch(foo) {
                case 'A':
                    p();
                    break;
            }
            switch(foo) {
                default:
                    p();
                    break;
            }
            for (var a = []; ; ) { }
            for (var elem of list) { }
            """);

        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("if(true){p();}switch(foo){case'A':p();break;}switch(foo){default:p();break;}for(var a=[];;){}for(var elem of list){}", code);
    }

    [Test]
    public void ToJavaScriptTest2()
    {
        var source =
            """
            let tips = [
              "Click on any AST node with a '+' to expand it",

              "Hovering over a node highlights the \
               corresponding location in the source code",

              "Shift click on an AST node to expand the whole subtree"
            ];

            function printTips()
            {
                tips.forEach((tip, i) => console.log(`Tip ${ i}:` +tip));
            }
            """;
        source = Regex.Replace(source, @"\r\n|\n\r|\n|\r", Environment.NewLine);

        var parser = new Parser();
        var program = parser.ParseScript(source);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        var expected = Regex.Replace(
            "let tips=[\"Click on any AST node with a '+' to expand it\",\"Hovering over a node highlights the \\\n   corresponding location in the source code\",\"Shift click on an AST node to expand the whole subtree\"];function printTips(){tips.forEach((tip,i)=>console.log(`Tip ${i}:`+tip));}",
            @"\r\n|\n\r|\n|\r", Environment.NewLine);

        Assert.Equal(expected, code);
    }

    [Test]
    public void ToJavaScriptTest3()
    {
        var parser = new Parser();
        var program = parser.ParseModule(
            """
            export class aa extends HTMLElement{
                constructor(a, b)
                {
                    super(a);
                    this._div = document.createElement('div');
                }
                static get is() {
                    return 'aa';
                }
            }
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("export class aa extends HTMLElement{constructor(a,b){super(a);this._div=document.createElement('div');}static get is(){return'aa';}}", code);
    }

    [Test]
    public void ToJavaScriptTest4()
    {
        var source =
            """
            import { MccDialog } from '../mccDialogHandler';
            import { commonClient, bb as f } from '../commonClient/commonClient';
            import ii, { hh, jj } from '../commonClient/commonClient';
            import '../commonClient/commonClient';
            import aa from 'module-name';
            import zz, * as ff from 'module-name';
            import * as name from 'module-name';
            import('qq');
            a++;
            --a;
            export function checkSecurityAnswerCodeDirect(result) {
                if (!result) {
                    MccDialog.warning({
                        title: 'SecurityClientErrorOccured',
                        message: '<p>internal error, check console</p>',
                    });
                    return false;
                }
                switch (result.SecurityAnswerCode) {
                    case 'Allowed':
                        return true;
                    case 'Exception':
                        MccDialog.warning({
                            title: 'SecurityClientInfoTitle',
                            message: '<p><t-t>SecurityClientExceptionOccured</t-t></p><p><t-t>Exception</t-t>: <t-t>' + result.Message + '</t-t></p>' + result.StackTrace,
                        });
                        return false;
                    case 'Error':
                        MccDialog.warning({
                            title: 'SecurityClientErrorOccured',
                            message: '<p>' +
                                commonClient.getTranslation('SecurityClientMessage') +
                                ': ' +
                                commonClient.getTranslation(result.Message) +
                                '</p>' +
                                (result.MessageDetails ? '<p><t-t>SecurityClientDetails</t-t>: <t-t>' + result.MessageDetails + '</t-t></p>' : ' '),
                        });
                        return false;
                    default: {
                        let messagesnippet = '<p><t-t>SecurityClient_' + result.SecurityAnswerCode + '</t-t></p>';
                        if (result.Message !== undefined && result.SecurityAnswerCode === 'LoginFailed') {
                            messagesnippet += '\n\n<t-t>SecurityClient_InternalServerErrorMessage</t-t>\n<t-t>' + result.Message + '</t-t>';
                        }
                        if (result.Role) {
                            messagesnippet += '<p><t-t>SecurityClient_CheckedRole</t-t>' + '  [' + result.Role + ']' + '</p>';
                        }
                        MccDialog.warning({
                            title: 'SecurityClientInfoTitle',
                            message: messagesnippet,
                        });
                        return false;
                    }
                }
            }
            """;

        var parser = new Parser();
        var program = parser.ParseModule(source);
        var code = AstToJavaScript.ToJavaScript(program, s_formattingOptions);

        var expected = """
            import { MccDialog } from '../mccDialogHandler';
            import { commonClient, bb as f } from '../commonClient/commonClient';
            import ii, { hh, jj } from '../commonClient/commonClient';
            import '../commonClient/commonClient';
            import aa from 'module-name';
            import zz, * as ff from 'module-name';
            import * as name from 'module-name';
            import('qq');
            a++;
            --a;
            export function checkSecurityAnswerCodeDirect(result) {
                if (!result) {
                    MccDialog.warning({
                        title: 'SecurityClientErrorOccured',
                        message: '<p>internal error, check console</p>'
                    });
                    return false;
                }
                switch (result.SecurityAnswerCode) {
                    case 'Allowed':
                        return true;
                    case 'Exception':
                        MccDialog.warning({
                            title: 'SecurityClientInfoTitle',
                            message: '<p><t-t>SecurityClientExceptionOccured</t-t></p><p><t-t>Exception</t-t>: <t-t>' + result.Message + '</t-t></p>' + result.StackTrace
                        });
                        return false;
                    case 'Error':
                        MccDialog.warning({
                            title: 'SecurityClientErrorOccured',
                            message: '<p>' + commonClient.getTranslation('SecurityClientMessage') + ': ' + commonClient.getTranslation(result.Message) + '</p>' + (result.MessageDetails ? '<p><t-t>SecurityClientDetails</t-t>: <t-t>' + result.MessageDetails + '</t-t></p>' : ' ')
                        });
                        return false;
                    default: {
                        let messagesnippet = '<p><t-t>SecurityClient_' + result.SecurityAnswerCode + '</t-t></p>';
                        if (result.Message !== undefined && result.SecurityAnswerCode === 'LoginFailed') {
                            messagesnippet += '\n\n<t-t>SecurityClient_InternalServerErrorMessage</t-t>\n<t-t>' + result.Message + '</t-t>';
                        }
                        if (result.Role) {
                            messagesnippet += '<p><t-t>SecurityClient_CheckedRole</t-t>' + '  [' + result.Role + ']' + '</p>';
                        }
                        MccDialog.warning({
                            title: 'SecurityClientInfoTitle',
                            message: messagesnippet
                        });
                        return false;
                    }
                }
            }

            """;
        expected = Regex.Replace(expected, @"\r\n|\n\r|\n|\r", Environment.NewLine);

        Assert.Equal(expected, code);
    }

    [Test]
    public void ToJavaScriptTest5()
    {
        var source =
            """
            (function () {
              'use strict';
            })();

            (class ApplyShimInterface {
              constructor() {
                this.customStyleInterface = null;
                applyShim['invalidCallback'] = ApplyShimUtils.invalidate;
              }
            });

            (
              a
            )();


            aa({});

            (function aa(){});
            """;

        var parser = new Parser();
        var program = parser.ParseScript(source);
        var code = AstToJavaScript.ToJavaScript(program, s_formattingOptions);

        var expected =
            """
            (function() {
                'use strict';
            })();
            (class ApplyShimInterface {
                constructor() {
                    this.customStyleInterface = null;
                    applyShim['invalidCallback'] = ApplyShimUtils.invalidate;
                }
            });
            a();
            aa({});
            (function aa() {
            });

            """;
        expected = Regex.Replace(expected, @"\r\n|\n\r|\n|\r", Environment.NewLine);

        Assert.Equal(expected, code);
    }

    [Test]
    public void ToJavaScriptTest6()
    {
        var source =
            """
            function _createClass(Constructor, protoProps, staticProps) {
                if (protoProps) _defineProperties(Constructor.prototype, protoProps);
                if (staticProps) _defineProperties(Constructor, staticProps);
                return Constructor;
            }
            """;

        var parser = new Parser();
        var program = parser.ParseScript(source);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("function _createClass(Constructor,protoProps,staticProps){if(protoProps)_defineProperties(Constructor.prototype,protoProps);if(staticProps)_defineProperties(Constructor,staticProps);return Constructor;}", code);
    }

    [Test]
    public void ToJavaScriptTest7()
    {
        var parser = new Parser();
        var program = parser.ParseScript(
            """
            if ((x ? a.nodeName.toLowerCase() === f : 1 === a.nodeType) && ++d && (p && ((i = (o = a[S] || (a[S] = {}))[a.uniqueID] || (o[a.uniqueID] = {}))[h] = [k, d]), a === e))
            {
            }
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("if((x?a.nodeName.toLowerCase()===f:1===a.nodeType)&&++d&&(p&&((i=(o=a[S]||(a[S]={}))[a.uniqueID]||(o[a.uniqueID]={}))[h]=[k,d]),a===e)){}", code);
    }

    [Test]
    public void ToJavaScriptTest8()
    {
        var parser = new Parser();
        var program = parser.ParseScript(
            """
            class a extends b {
                constructor() {
                    super();
                    this.g=1;
                }

                q=1;
                r='cc';
            }
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("class a extends b{constructor(){super();this.g=1;}q=1;r='cc';}", code);
    }

    [Test]
    public void ToJavaScriptTest9()
    {
        var parser = new Parser();
        var program = parser.ParseScript(
            """
            d = (s = (r = (i = (o = (a = c)[S] || (a[S] = {}))[a.uniqueID] || (o[a.uniqueID] = {}))[h] || [])[0] === k && r[1]) && r[2], a = s && c.childNodes[s];
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("d=(s=(r=(i=(o=(a=c)[S]||(a[S]={}))[a.uniqueID]||(o[a.uniqueID]={}))[h]||[])[0]===k&&r[1])&&r[2],a=s&&c.childNodes[s];", code);
    }

    [Test]
    public void ToJavaScriptTest10()
    {
        var parser = new Parser();
        var program = parser.ParseScript(
            """
            m = (z.document, !!v.documentElement && !!v.head && 'function' == typeof v.addEventListener && v.createElement, ~a.indexOf('MSIE') || a.indexOf('Trident/'), '___FONT_AWESOME___')
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("m=(z.document,!!v.documentElement&&!!v.head&&'function'==typeof v.addEventListener&&v.createElement,~a.indexOf('MSIE')||a.indexOf('Trident/'),'___FONT_AWESOME___');", code);
    }

    [Test]
    public void ToJavaScriptTest11()
    {
        var parser = new Parser();
        var program = parser.ParseScript(
            """
            var h = (c.navigator || {}).userAgent,
                a = void 0 === h ? '' : h,
                z = c,
                v = l,
                m = (z.document, !!v.documentElement && !!v.head && 'function' == typeof v.addEventListener && v.createElement, ~a.indexOf('MSIE') || a.indexOf('Trident/'), '___FONT_AWESOME___'),
                e = function() {
                    try {
                        return !0
                    } catch (c) {
                        return !1
                    }
                }();
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("var h=(c.navigator||{}).userAgent,a=void 0===h?'':h,z=c,v=l,m=(z.document,!!v.documentElement&&!!v.head&&'function'==typeof v.addEventListener&&v.createElement,~a.indexOf('MSIE')||a.indexOf('Trident/'),'___FONT_AWESOME___'),e=function(){try{return!0;}catch(c){return!1;}}();", code);
    }

    [Test]
    public void ToJavaScriptTest12()
    {
        var parser = new Parser();
        var program = parser.ParseScript(
            """
            var a = {
            children: (b = O, 'g' === b.tag ? b.children : [b])
            }
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("var a={children:(b=O,'g'===b.tag?b.children:[b])};", code);
    }

    [Test]
    public void ToJavaScriptTest13()
    {
        var parser = new Parser();
        var program = parser.ParseScript(
            """
            if (e.IsWebService)
            	if (h = e.HttpRequest.responseXML, 'undefined' == typeof h) Trace.Write('Error: ' + e.UniqueId + ' data has no properties!'), m = !0;
            	else try {
            		h.setProperty('SelectionLanguage', 'XPath')
            	} catch (l) {
            		Trace.Write('Error: data.setProperty(', SelectionLanguage, ', ', XPath, ') because ' + l.message)
            	} else h = e.HttpRequest.responseText;
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("if(e.IsWebService)if(h=e.HttpRequest.responseXML,'undefined'==typeof h)Trace.Write('Error: '+e.UniqueId+' data has no properties!'),m=!0;else try{h.setProperty('SelectionLanguage','XPath');}catch(l){Trace.Write('Error: data.setProperty(',SelectionLanguage,', ',XPath,') because '+l.message);}else h=e.HttpRequest.responseText;", code);
    }

    [Test]
    public void ToJavaScriptTest14()
    {
        var source = """
            function tt(t, r) {
              var n, e, i = b(t),
                  s = b(r);
              if (s && (e = ft(r)), i);
              else if (s) return D(t, e) ? void $(t, e) : (n = l(e, t), G(t, n), void ht(t));
              var g, o, f;
              for (f = t.length < r.length ? t.length : r.length, o = 0, g = 0; f > g; g++) o += t[g] + r[g], t[g] = o & _t, o >>= at;
              for (g = f; o && g < t.length; g++) o += t[g], t[g] = o & _t, o >>= at
            }
            """;

        var parser = new Parser();
        var program = parser.ParseScript(source);
        var code = AstToJavaScript.ToJavaScript(program, s_formattingOptions);

        var expected =
            """
            function tt(t, r) {
                var n, e, i = b(t), s = b(r);
                if (s && (e = ft(r)), i)
                    ;
                else if (s)
                    return D(t, e) ? void $(t, e) : (n = l(e, t), G(t, n), void ht(t));
                var g, o, f;
                for (f = t.length < r.length ? t.length : r.length, o = 0, g = 0; f > g; g++)
                    o += t[g] + r[g], t[g] = o & _t, o >>= at;
                for (g = f; o && g < t.length; g++)
                    o += t[g], t[g] = o & _t, o >>= at;
            }

            """;
        expected = Regex.Replace(expected, @"\r\n|\n\r|\n|\r", Environment.NewLine);

        Assert.Equal(expected, code);
    }

    [Test]
    public void ToJavaScriptTest15()
    {
        var parser = new Parser();
        var program = parser.ParseScript(
            """
            h='M'+(+new Date).toString(36)
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("h='M'+(+new Date).toString(36);", code);
    }

    [Test]
    public void ToJavaScriptTest16()
    {
        var parser = new Parser();
        var program = parser.ParseScript(
            """
            input.onchange = async (e) => {
                const files = await readFiles(input.files, readMode);
                document.body.removeChild(input);
                resolve(files);
            };
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("input.onchange=async e=>{const files=await readFiles(input.files,readMode);document.body.removeChild(input);resolve(files);};", code);
    }

    [Test]
    public void ToJavaScriptTest17()
    {
        var parser = new Parser();
        var program = parser.ParseModule(
            """
            export const Base = LegacyElementMixin(HTMLElement).prototype;
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("export const Base=LegacyElementMixin(HTMLElement).prototype;", code);
    }

    [Test]
    public void ToJavaScriptTest18()
    {
        var parser = new Parser();
        var program = parser.ParseScript(
            """
            let {is} = getIsExtends(element);
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("let{is}=getIsExtends(element);", code);
    }

    [Test]
    public void ToJavaScriptTest19()
    {
        var parser = new Parser();
        var program = parser.ParseModule(
            """
            export const wrap =
              (window['ShadyDOM'] && window['ShadyDOM']['wrap']) || (node => node);
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("export const wrap=window['ShadyDOM']&&window['ShadyDOM']['wrap']||(node=>node);", code);
    }

    [Test]
    public void ToJavaScriptTest20()
    {
        var parser = new Parser();
        var program = parser.ParseModule(
            """
            export {}
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("export{};", code);
    }

    [Test]
    public void ToJavaScriptTest21()
    {
        var parser = new Parser();
        var program = parser.ParseScript(
            """
            (() => {
              mutablePropertyChange = MutableData._mutablePropertyChange;
            })();
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("(()=>{mutablePropertyChange=MutableData._mutablePropertyChange;})();", code);
    }

    [Test]
    public void ToJavaScriptTest22()
    {
        var parser = new Parser();
        var program = parser.ParseScript(
            """
            var Ol, jl = new (function() {
                var l, h, z;
                return l = c
            }())
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("var Ol,jl=new(function(){var l,h,z;return l=c;}());", code);
    }

    [Test]
    public void ToJavaScriptTest23()
    {
        var parser = new Parser();
        var program = parser.ParseScript(
            """
            [y, {
                [Symbol.iterator]() {
                    return b
                },a:5
            }]
            """);
        var code = program.ToJavaScript(s_customCompactWriterOptions, AstToJavaScriptOptions.Default);

        Assert.Equal("[y,{[Symbol.iterator](){return b;},a:5}];", code);
    }

    [Test]
    public void ToJavaScriptTest24()
    {
        var source =
            """

            class A { 
            *[Symbol.iterator]() {
                            let L = this._first;
                            for (; L !== _.Undefined; )
                                yield L.element,
                                L = L.next
                        }
            }
                    
            """;

        var parser = new Parser();
        var program = parser.ParseScript(source);
        var code = AstToJavaScript.ToJavaScript(program, s_formattingOptions);

        var expected =
            """
            class A {
                *[Symbol.iterator]() {
                    let L = this._first;
                    for (; L !== _.Undefined; )
                        yield L.element, L = L.next;
                }
            }

            """;
        expected = Regex.Replace(expected, @"\r\n|\n\r|\n|\r", Environment.NewLine);

        Assert.Equal(expected, code);
    }

    [Test]
    public void ToJavaScriptTest25()
    {
        var source = """
            var i = function e(i) {
                var r = n[i];
                if (void 0 !== r)
                    return r.exports;
                var a = n[i] = {
                    exports: {}
                };
                return t[i](a, a.exports, e),
                a.exports
            }(15);     
            """;

        var parser = new Parser();
        var program = parser.ParseScript(source);
        var code = AstToJavaScript.ToJavaScript(program, s_formattingOptions);

        var expected =
            """
            var i = function e(i) {
                var r = n[i];
                if (void 0 !== r)
                    return r.exports;
                var a = n[i] = {
                    exports: {}
                };
                return t[i](a, a.exports, e), a.exports;
            }(15);

            """;
        expected = Regex.Replace(expected, @"\r\n|\n\r|\n|\r", Environment.NewLine);

        Assert.Equal(expected, code);
    }

    [Test]
    public void ToJavaScriptTest26()
    {
        var source =
            """
            class A {
                aa() {
                    let a = 1;
                }
            }
            var b = 1;
            var c;
            if (b == 2) {
                c = 1;
            } else {
                c = 3;
            }

            """;

        var parser = new Parser();
        var program = parser.ParseScript(source);
        var code = AstToJavaScript.ToJavaScript(program, s_formattingOptions);

        Assert.Equal(source, code);
    }

    [Test]
    [Arguments("a + -b", false, "a+-b")]
    [Arguments("a + +b", false, "a+ +b")]
    [Arguments("a + +b", true, null)]
    [Arguments("a + --b", false, "a+--b")]
    [Arguments("a + ++b", false, "a+ ++b")]
    [Arguments("a + ++b", true, null)]
    [Arguments("a + -b * 2", false, "a+-b*2")]
    [Arguments("a + +b * 2", false, "a+ +b*2")]
    [Arguments("a + +b * 2", true, null)]
    [Arguments("a + --b * 2", false, "a+--b*2")]
    [Arguments("a + ++b * 2", false, "a+ ++b*2")]
    [Arguments("a + ++b * 2", true, null)]
    [Arguments("a + (+b) ** 2", false, "a+(+b)**2")]
    [Arguments("a + (+b) ** 2", true, null)]
    [Arguments("a + ++b ** 2", false, "a+ ++b**2")]
    [Arguments("a + ++b ** 2", true, null)]
    [Arguments("a++ - b", false, "a++-b")]
    [Arguments("a++ + b", false, "a+++b")]
    [Arguments("a++ + b", true, null)]
    [Arguments("a++ + +b", false, "a+++ +b")]
    [Arguments("a++ + +b", true, null)]
    [Arguments("a++ + ++b", false, "a+++ ++b")]
    [Arguments("a++ + ++b", true, null)]

    [Arguments("a - +b", false, "a-+b")]
    [Arguments("a - -b", false, "a- -b")]
    [Arguments("a - -b", true, null)]
    [Arguments("a - ++b", false, "a-++b")]
    [Arguments("a - --b", false, "a- --b")]
    [Arguments("a - --b", true, null)]
    [Arguments("a - +b * 2", false, "a-+b*2")]
    [Arguments("a - -b * 2", false, "a- -b*2")]
    [Arguments("a - -b * 2", true, null)]
    [Arguments("a - ++b * 2", false, "a-++b*2")]
    [Arguments("a - --b * 2", false, "a- --b*2")]
    [Arguments("a - --b * 2", true, null)]
    [Arguments("a - (-b) ** 2", false, "a-(-b)**2")]
    [Arguments("a - (-b) ** 2", true, null)]
    [Arguments("a - --b ** 2", false, "a- --b**2")]
    [Arguments("a - --b ** 2", true, null)]
    [Arguments("a-- + b", false, "a--+b")]
    [Arguments("a-- - b", false, "a---b")]
    [Arguments("a-- - b", true, null)]
    [Arguments("a-- - -b", false, "a--- -b")]
    [Arguments("a-- - -b", true, null)]
    [Arguments("a-- - --b", false, "a--- --b")]
    [Arguments("a-- - --b", true, null)]

    [Arguments("a + +(+b)", false, "a+ + +b")]
    [Arguments("a + +(+b)", true, null)]
    [Arguments("a + +(-b)", false, "a+ +-b")]
    [Arguments("a + +(-b)", true, null)]
    [Arguments("a + -(+b)", false, "a+-+b")]
    [Arguments("a + -(+b)", true, null)]
    [Arguments("a + -(-b)", false, "a+- -b")]
    [Arguments("a + -(-b)", true, null)]
    [Arguments("a + +(++b)", false, "a+ + ++b")]
    [Arguments("a + +(++b)", true, null)]
    [Arguments("a + -(++b)", false, "a+-++b")]
    [Arguments("a + -(++b)", true, null)]
    [Arguments("a + -(~b)", false, "a+-~b")]
    [Arguments("a + -(~b)", true, null)]

    [Arguments("a - -(-b)", false, "a- - -b")]
    [Arguments("a - -(-b)", true, null)]
    [Arguments("a - -(+b)", false, "a- -+b")]
    [Arguments("a - -(+b)", true, null)]
    [Arguments("a - +(-b)", false, "a-+-b")]
    [Arguments("a - +(-b)", true, null)]
    [Arguments("a - +(+b)", false, "a-+ +b")]
    [Arguments("a - +(+b)", true, null)]
    [Arguments("a - -(--b)", false, "a- - --b")]
    [Arguments("a - -(--b)", true, null)]
    [Arguments("a - +(--b)", false, "a-+--b")]
    [Arguments("a - +(--b)", true, null)]
    [Arguments("a - +(~b)", false, "a-+~b")]
    [Arguments("a - +(~b)", true, null)]

    [Arguments("a / (/x/, b)", false, "a/(/x/,b)")]
    [Arguments("a / (/x/, b)", true, null)]
    [Arguments("a / /x/", false, "a/ /x/")]
    [Arguments("a / /x/", true, null)]

    [Arguments("a < --b", false, "a<--b")]
    [Arguments("a < --b", true, null)]
    [Arguments("a < !(--b, c)", false, "a<!(--b,c)")]
    [Arguments("a < !(--b, c)", true, null)]
    [Arguments("a < !(--b)", false, "a<! --b")]
    [Arguments("a < !(--b)", true, null)]
    [Arguments("(a, b--) > c", false, "(a,b--)>c")]
    [Arguments("(a, b--) > c", true, null)]
    [Arguments("b-- > c", false, "b-- >c")]
    [Arguments("b-- > c", true, null)]

    [Arguments("+(-(~(!x++))), -(-x)", false, "+-~!x++,- -x")]
    [Arguments("+(-(~(!x++))), -(-x)", true, null)]
    [Arguments("(() => {\n  if (true)\n    +(-(~(!x++))), -(-x);\n})()", false, "(()=>{if(true)+-~!x++,- -x})()")]
    [Arguments("(() => {\n  if (true)\n    +(-(~(!x++))), -(-x);\n})()", true, null)]
    public void ToJavaScriptTest_AmbiguousOperatorSequence_ShouldBeDisambiguated(string source, bool format, string? expectedCode)
    {
        source = source.Replace("\n", Environment.NewLine);

        var parser = new Parser();
        var program = parser.ParseExpression(source);
        var code = AstToJavaScript.ToJavaScript(program, format);
        Assert.Equal(expectedCode ?? source, code);

        var programReparsed = parser.ParseExpression(code);
        Assert.Equal(program.DescendantNodesAndSelf(), programReparsed.DescendantNodesAndSelf(), NodeTypeEqualityComparer.Default);
    }

    [Test]
    [Arguments("a && b ?? c", true)]
    [Arguments("(a && b) ?? c", false)]
    [Arguments("a && (b ?? c)", false)]
    [Arguments("a ?? b && c", true)]
    [Arguments("(a ?? b) && c", false)]
    [Arguments("a ?? (b && c)", false)]
    [Arguments("a || b ?? c", true)]
    [Arguments("(a || b) ?? c", false)]
    [Arguments("a || (b ?? c)", false)]
    [Arguments("a ?? b || c", true)]
    [Arguments("(a ?? b) || c", false)]
    [Arguments("a ?? (b || c)", false)]
    [Arguments("a ?? b || c ?? d", true)]
    [Arguments("(a ?? b) || c ?? d", true)]
    [Arguments("a ?? (b || c) ?? d", false)]
    [Arguments("a ?? b || (c ?? d)", true)]
    [Arguments("(a ?? b) || (c ?? d)", false)]
    [Arguments("void a && b ?? c", true)]
    [Arguments("(void a && b) ?? c", false)]
    [Arguments("a ?? void b && c", true)]
    [Arguments("a ?? (void b && c)", false)]
    [Arguments("a ?? void (b && c)", false)]
    [Arguments("function* f() {\n  yield a && b ?? c;\n}", true)]
    [Arguments("function* f() {\n  (yield a && b) ?? c;\n}", false)]
    [Arguments("function* f() {\n  a ?? yield b && c;\n}", true)]
    [Arguments("function* f() {\n  a ?? (yield b && c);\n}", false)]
    [Arguments("function* f() {\n  a ?? yield (b && c);\n}", true)]
    [Arguments("n || o === \"back\" ? (n ?? \"\") || \"back\" : \"\"", false)]
    public void ToJavaScriptTest_NullishCoalescingMixedWithLogicalAndOr_ShouldBeParenthesized(string source, bool expectParseError)
    {
        source = source.Replace("\n", Environment.NewLine);
        var parser = new Parser();
        if (!expectParseError)
        {
            var program = parser.ParseExpression(source);
            var code = AstToJavaScript.ToJavaScript(program, format: true);
            Assert.Equal(source, code);
        }
        else
        {
            Assert.Throws<SyntaxErrorException>(() => parser.ParseExpression(source));
        }
    }

    [Test]
    [Arguments("[,]")]
    [Arguments("[,,]")]
    [Arguments("[a,,]")]
    [Arguments("[,a]")]
    [Arguments("[a,,b]")]
    [Arguments("[,]=a")]
    [Arguments("[a,,]=b")]
    [Arguments("var[a,,]=b")]
    public void ToJavaScriptTest_OmittedArrayElements_ShouldBePreserved(string source)
    {
        var parser = new Parser();
        var program = parser.ParseScript(source);

        var code = AstToJavaScript.ToJavaScript(program);
        Assert.Equal(source, code);

        code = AstToJavaScript.ToJavaScript(program, format: true);
        Assert.Equal(source, AstToJavaScript.ToJavaScript(parser.ParseScript(code)));
    }

    [Test]
    [Arguments("new (import('x'));", "new(import('x'))")]
    [Arguments("new (import('x').y)();", "new(import('x')).y")]
    public void ToJavaScriptTest_AmbiguousNewCallee_ShouldBeParenthesized(string source, string expectedCode)
    {
        var parser = new Parser();
        var program = parser.ParseScript(source);

        var code = AstToJavaScript.ToJavaScript(program);
        Assert.Equal(expectedCode, code);
        Assert.Equal(expectedCode, AstToJavaScript.ToJavaScript(parser.ParseScript(code)));

        code = AstToJavaScript.ToJavaScript(program, format: true);
        Assert.Equal(expectedCode, AstToJavaScript.ToJavaScript(parser.ParseScript(code)));
    }

    [Test]
    [Arguments("for ((async) of a);", "for((async)of a);")]
    [Arguments("for (\\u0061sync of a);", "for((async)of a);")]
    [Arguments("async function f() { for await (async of a); }", "async function f(){for await(async of a);}")]
    [Arguments("for (async.x of a);", "for(async.x of a);")]
    [Arguments("for ((let).x of a);", "for((let).x of a);")]
    [Arguments("for ((let)[0] of a);", "for((let)[0]of a);")]
    [Arguments("for ((let)[0] in a);", "for((let)[0]in a);")]
    [Arguments("for ((let)[0];;);", "for((let)[0];;);")]
    public void ToJavaScriptTest_AmbiguousForLoopHead_ShouldBeParenthesized(string source, string expectedCode)
    {
        var parser = new Parser();
        var program = parser.ParseScript(source);

        var code = AstToJavaScript.ToJavaScript(program);
        Assert.Equal(expectedCode, code);
        Assert.Equal(expectedCode, AstToJavaScript.ToJavaScript(parser.ParseScript(code)));

        code = AstToJavaScript.ToJavaScript(program, format: true);
        Assert.Equal(expectedCode, AstToJavaScript.ToJavaScript(parser.ParseScript(code)));
    }

    [Test]
    [Arguments("('use strict');with(a);")]
    [Arguments("function f(){('use strict');with(a);}")]
    [Arguments("(function f(){('use strict');with(a);})")]
    [Arguments("x=()=>{('use strict');with(a);}")]
    [Arguments("x={get a(){('use strict');with(a);}}")]
    [Arguments("'a';('use strict');with(a);")]
    [Arguments("'use strict';a")]
    [Arguments("function f(){'use strict';a}")]
    [Arguments("'use strict';;'use strict'")]
    [Arguments("function f(){'use strict';;'use strict'}")]
    [Arguments("0;'b'")]
    [Arguments("()=>{0;'b'}")]
    [Arguments("('a');'b'")]
    [Arguments("()=>{('a');'b'}")]
    [Arguments("'a';'b';('c');'d'")]
    [Arguments("()=>{'a';'b';('c');'d'}")]
    [Arguments("{'a'}")]
    [Arguments("switch(a){case 0:'a'}")]
    [Arguments("class A{static{'a'}}")]
    public void ToJavaScriptTest_StringLiteralStatement_ShouldBeParenthesizedInDirectivePrologue(string source)
    {
        var parser = new Parser();
        var program = parser.ParseScript(source);

        var code = AstToJavaScript.ToJavaScript(program);
        Assert.Equal(source, code);

        code = AstToJavaScript.ToJavaScript(program, format: true);
        Assert.Equal(source, AstToJavaScript.ToJavaScript(parser.ParseScript(code)));
    }

    [Test]
    [Arguments("[a = b, c] = [];\n", false)]
    [Arguments("[a = (b, c)] = [];\n", false)]
    [Arguments("export default a, b;\n", true)]
    [Arguments("export default (a, b);\n", false)]
    public void ToJavaScriptTest_AmbiguousSequenceExpression_ShouldBeParenthesized(string source, bool expectParseError)
    {
        source = source.Replace("\n", Environment.NewLine);
        var parser = new Parser();
        if (!expectParseError)
        {
            var program = parser.ParseModule(source);
            var code = AstToJavaScript.ToJavaScript(program, format: true);
            Assert.Equal(source, code);
        }
        else
        {
            Assert.Throws<SyntaxErrorException>(() => parser.ParseExpression(source));
        }
    }

    private sealed class NodeTypeEqualityComparer : IEqualityComparer<Node?>
    {
        public static NodeTypeEqualityComparer Default = new NodeTypeEqualityComparer();

        public bool Equals(Node? x, Node? y) =>
            x is null && y is null ? true
            : x is null || y is null ? false
            : x.Type == y.Type;

        public int GetHashCode(Node? obj) => obj?.GetHashCode() ?? 0;
    }

    public static IEnumerable<(string, bool)> SourceFiles(string relativePath) => ParserTests.Fixtures(relativePath)
        .SelectMany<string, (string, bool)>(fixture =>
        [
            (fixture, false),
            (fixture, true),
        ]);

    [Test]
    [MethodDataSource(nameof(SourceFiles), Arguments = [ParserTests.FixturesDirName])]
    public void OriginalAndReparsedASTsShouldMatch(string fixture, bool preserveParens)
    {
        static T CreateParserOptions<T>(bool tolerant, ExperimentalESFeatures experimentalESFeatures, bool preserveParens) where T : ParserOptions, new() => new T
        {
            Tolerant = tolerant,
            AllowReturnOutsideFunction = tolerant,
            ExperimentalESFeatures = experimentalESFeatures,
        };

        var (parserOptionsFactory, parserFactory, convertToCode) = fixture.StartsWith("JSX", StringComparison.Ordinal)
            ? (CreateParserOptions<JsxParserOptions>,
                opts => new JsxParser((JsxParserOptions)opts),
                (node, format) => node.ToJsx(format))
            : (new Func<bool, ExperimentalESFeatures, bool, ParserOptions>(CreateParserOptions<ParserOptions>),
                new Func<ParserOptions, IParser>(opts => new Parser(opts)),
                new Func<Node, bool, string>((node, format) => node.ToJavaScript(format)));

        string treeFilePath, failureFilePath, moduleFilePath;
        var jsFilePath = Path.Combine(ParserTests.GetFixturesPath(), ParserTests.FixturesDirName, fixture);

        if (!ParserTests.Metadata.Value.TryGetValue(jsFilePath, out var metadata))
        {
            metadata = ParserTests.FixtureMetadata.Default;
        }

        if (metadata.Skip)
        {
            return;
        }

        var jsFileDirectoryName = Path.GetDirectoryName(jsFilePath)!;
        if (jsFilePath.EndsWith(".source.js", StringComparison.Ordinal))
        {
            treeFilePath = Path.Combine(jsFileDirectoryName, Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(jsFilePath))) + ".tree.json";
            failureFilePath = Path.Combine(jsFileDirectoryName, Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(jsFilePath))) + ".failure.json";
            moduleFilePath = Path.Combine(jsFileDirectoryName, Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(jsFilePath))) + ".module.json";
        }
        else
        {
            treeFilePath = Path.Combine(jsFileDirectoryName, Path.GetFileNameWithoutExtension(jsFilePath)) + ".tree.json";
            failureFilePath = Path.Combine(jsFileDirectoryName, Path.GetFileNameWithoutExtension(jsFilePath)) + ".failure.json";
            moduleFilePath = Path.Combine(jsFileDirectoryName, Path.GetFileNameWithoutExtension(jsFilePath)) + ".module.json";
        }

        var script = File.ReadAllText(jsFilePath);
        if (jsFilePath.EndsWith(".source.js", StringComparison.Ordinal))
        {
            var parser = new Parser();
            var program = parser.ParseScript(script);
            var source = program.Body.First().As<VariableDeclaration>().Declarations.First().As<VariableDeclarator>().Init!.As<StringLiteral>().Value;
            script = source;
        }

        var filename = Path.GetFileNameWithoutExtension(jsFilePath);

        if (filename.Contains("error")
            || filename.Contains("invalid") && (!filename.Contains("invalid-yield-object-") && !filename.Contains("attribute-invalid-entity")))
        {
            return;
        }

        var isModule =
            filename.Contains("module")
            || filename.Contains("export")
            || filename.Contains("import");

        if (!filename.Contains(".module"))
        {
            isModule &= !jsFilePath.Contains("dynamic-import") && !jsFilePath.Contains("script");
        }

        var sourceType = isModule
            ? SourceType.Module
            : SourceType.Script;

        Program expectedAst;
        if (File.Exists(moduleFilePath))
        {
            sourceType = SourceType.Module;
        }
        else if (!File.Exists(treeFilePath))
        {
            return;
        }

        var experimentalESFeatures = jsFilePath.Contains("experimental") ? ExperimentalESFeatures.All : ExperimentalESFeatures.None;
        var parserOptions = parserOptionsFactory(false, experimentalESFeatures, preserveParens);

        try { expectedAst = Parse(sourceType, script, parserOptions, parserFactory); }
        catch (SyntaxErrorException) { return; }

        var generatedScript = convertToCode(expectedAst, false);

        var actualAst = Parse(sourceType, generatedScript, parserOptions, parserFactory);

        // This compares the node types only.
        // TODO: more detailed comparison.
        Assert.Equal(expectedAst.DescendantNodesAndSelf(), actualAst.DescendantNodesAndSelf(), NodeTypeEqualityComparer.Default);

        generatedScript = convertToCode(expectedAst, true);

        actualAst = Parse(sourceType, generatedScript, parserOptions, parserFactory);

        // This compares the node types only.
        // TODO: more detailed comparison.
        Assert.Equal(expectedAst.DescendantNodesAndSelf(), actualAst.DescendantNodesAndSelf(), NodeTypeEqualityComparer.Default);
    }

    private static Program Parse(SourceType sourceType, string source,
        ParserOptions parserOptions, Func<ParserOptions, IParser> parserFactory)
    {
        var parser = parserFactory(parserOptions);
        var program = sourceType == SourceType.Script ? (Program)parser.ParseScript(source) : parser.ParseModule(source);

        return program;
    }

    private record class CustomCompactJavaScriptTextWriterOptions : JavaScriptTextWriterOptions
    {
        protected internal override JavaScriptTextWriter CreateWriter(TextWriter writer) => new CustomCompactJavaScriptTextWriter(writer, this);
    }

    private sealed class CustomCompactJavaScriptTextWriter : JavaScriptTextWriter
    {
        public CustomCompactJavaScriptTextWriter(TextWriter writer, CustomCompactJavaScriptTextWriterOptions options) : base(writer, options) { }

        public override void EndStatement(StatementFlags flags, ref WriteContext context)
        {
            if (flags.HasFlagFast(StatementFlags.NeedsSemicolon) || ShouldTerminateStatementAnyway(context.GetNodePropertyValue<Statement>(), flags, ref context))
            {
                WritePunctuator(";", TokenFlags.Trailing | TokenFlags.TrailingSpaceRecommended, ref context);
            }
        }

        public override void EndStatementListItem(int index, int count, StatementFlags flags, ref WriteContext context)
        {
            if (flags.HasFlagFast(StatementFlags.NeedsSemicolon) || ShouldTerminateStatementAnyway(context.GetNodePropertyListValue<Statement>()[index], flags, ref context))
            {
                WritePunctuator(";", TokenFlags.Trailing | TokenFlags.TrailingSpaceRecommended, ref context);
            }
        }

        private static bool ShouldTerminateStatementAnyway(Statement statement, StatementFlags flags, ref WriteContext context)
        {
            return statement.Type switch
            {
                NodeType.DoWhileStatement => true,
                _ => false
            };
        }
    }
}
