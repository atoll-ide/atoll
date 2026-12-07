using System.Collections.Generic;
using System.IO;
using System.Linq;
using Atoll.Core.Editing;
using Xunit;

namespace Atoll.Core.Tests;

public class ReferencedFilesTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "proj"));

    private static string P(params string[] parts) => Path.Combine(new[] { Root }.Concat(parts).ToArray());

    private static IReadOnlyList<string> Find(string text, string file, params string[] existing)
    {
        var set = new HashSet<string>(existing, System.StringComparer.OrdinalIgnoreCase);
        return ReferencedFiles.Find(text, file, Root, set.Contains);
    }

    [Fact]
    public void JsImports_WithAndWithoutExtension_AndIndex()
    {
        var file = P("src", "app.ts");
        var text = """
            import data from './config.json';
            import { x } from "../lib/util";
            const ui = require('./ui');
            import React from 'react';
            console.log("hello world.");
            """;

        var found = Find(text, file, P("src", "config.json"), P("lib", "util.ts"), P("src", "ui", "index.js"));

        Assert.Equal(new[] { P("src", "config.json"), P("lib", "util.ts"), P("src", "ui", "index.js") }, found);
    }

    [Fact]
    public void Scss_BareNamesAndPartials()
    {
        var file = P("styles", "main.scss");
        var found = Find("@use 'sass:math';\n@import 'vars', 'base/mixins';", file, P("styles", "_vars.scss"), P("styles", "base", "mixins.scss"));

        Assert.Equal(new[] { P("styles", "_vars.scss"), P("styles", "base", "mixins.scss") }, found);
    }

    [Fact]
    public void HtmlPhpCPython_AndRootRelative()
    {
        Assert.Equal(new[] { P("js", "app.js"), P("css", "site.css") },
            Find("<script src=\"/js/app.js\"></script><link href='css/site.css'><a href=\"https://x.org/a.html\">", P("index.html"),
                P("js", "app.js"), P("css", "site.css")));
        Assert.Equal(new[] { P("inc", "header.php") }, Find("<?php include 'inc/header.php'; ?>", P("index.php"), P("inc", "header.php")));
        Assert.Equal(new[] { P("src", "shape.h") }, Find("#include \"shape.h\"\n#include <vector>", P("src", "main.cpp"), P("src", "shape.h")));
        Assert.Equal(new[] { P("data.json") }, Find("with open('data.json') as f:", P("main.py"), P("data.json")));
    }

    [Fact]
    public void MissingFiles_TheFileItself_AndDuplicates_AreLeftOut()
    {
        var file = P("a.js");
        Assert.Equal(new[] { P("b.js") }, Find("import './a.js'; import './b'; import './b.js'; import './nope';", file, file, P("b.js")));
    }

    [Theory]
    [InlineData("./config.json", false, true)]
    [InlineData("../x", false, true)]
    [InlineData("data.json", false, true)]
    [InlineData("react", false, false)]
    [InlineData("vars", true, true)]
    [InlineData("https://example.com/a.js", false, false)]
    [InlineData("#section", false, false)]
    [InlineData("sass:math", true, false)]
    [InlineData("@scope/pkg", false, false)]
    [InlineData("hello world.", false, false)]
    [InlineData("C:/x/y.txt", false, true)]
    public void WhatLooksLikeAPath(string value, bool bare, bool expected) =>
        Assert.Equal(expected, ReferencedFiles.LooksLikePath(value, bare));

    [Fact]
    public void Families()
    {
        Assert.True(LanguageFamilies.AreRelated("typescriptreact", "typescript"));
        Assert.True(LanguageFamilies.AreRelated("scss", "css"));
        Assert.False(LanguageFamilies.AreRelated("scss", "php"));
        Assert.True(LanguageFamilies.AreRelated("markdown", "markdown"));
    }
}
