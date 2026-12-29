import XCTest

/// Il percorso completo con il catalogo inventato, con una schermata per ogni passo.
final class FlowTests: XCTestCase {
    @MainActor private func launch(_ options: String...) -> XCUIApplication {
        continueAfterFailure = false
        let app = XCUIApplication()
        app.launchArguments = ["-demo"] + options
        app.launch()
        return app
    }

    @MainActor private func shot(_ name: String) {
        let picture = XCTAttachment(screenshot: XCUIScreen.main.screenshot())
        picture.name = name
        picture.lifetime = .keepAlways
        add(picture)
    }

    @MainActor private func pickSongs(_ app: XCUIApplication, _ text: String, _ count: Int) {
        let field = app.searchFields.firstMatch
        XCTAssertTrue(field.waitForExistence(timeout: 20))
        field.tap()
        field.typeText(text)
        let tracks = app.buttons.matching(identifier: "track")
        XCTAssertTrue(tracks.firstMatch.waitForExistence(timeout: 10))
        for i in 0..<count { tracks.element(boundBy: i).tap() }
    }

    @MainActor func testWholeFlow() {
        let app = launch("-slow", "-language", "italian")
        XCTAssertTrue(app.staticTexts["In treno"].waitForExistence(timeout: 20))
        shot("01-inizio")
        app.staticTexts["In treno"].tap()
        XCTAssertTrue(app.buttons["track"].firstMatch.waitForExistence(timeout: 10))
        shot("02-playlist")
        app.navigationBars.buttons.firstMatch.tap()
        pickSongs(app, "no", 4)
        shot("03-ricerca")
        app.buttons["compose"].tap()
        XCTAssertTrue(app.buttons["generate"].waitForExistence(timeout: 5))
        shot("04-componi")
        let name = app.textFields["name"]
        name.tap()
        name.typeText("Sere d’inverno\n")
        app.buttons["generate"].tap()
        XCTAssertTrue(app.buttons["Annulla"].waitForExistence(timeout: 5))
        sleep(1)
        shot("05-cerca")
        XCTAssertTrue(app.cells.element(boundBy: 2).waitForExistence(timeout: 40))
        shot("06-riempie")
        XCTAssertTrue(app.buttons["save"].waitForExistence(timeout: 60))
        sleep(1)
        shot("07-pronta")
        app.cells.element(boundBy: 1).swipeLeft()
        shot("08-togli")
        app.buttons["Togli"].firstMatch.tap()
        XCTAssertTrue(app.buttons["undo"].waitForExistence(timeout: 5))
        shot("09-tolto")
        app.buttons["undo"].tap()
        // L'avviso dura pochi secondi e un simulatore lento può perderlo: conta che il brano sia cambiato.
        let first = app.descendants(matching: .any).matching(identifier: "result").firstMatch
        let before = first.label
        XCTAssertFalse(before.isEmpty)
        app.cells.element(boundBy: 0).swipeRight()
        app.buttons["Sostituisci"].firstMatch.tap()
        let changed = expectation(for: NSPredicate(format: "label != %@", before), evaluatedWith: first)
        wait(for: [changed], timeout: 30)
        app.buttons["save"].tap()
        XCTAssertTrue(app.buttons["open"].waitForExistence(timeout: 20))
        shot("10-salvata")
    }

    @MainActor func testLongPlaylistInEnglish() {
        let app = launch("-language", "english")
        pickSongs(app, "no", 6)
        app.buttons["compose"].tap()
        let count = app.textFields["count"]
        XCTAssertTrue(count.waitForExistence(timeout: 5))
        count.tap()
        count.typeText(XCUIKeyboardKey.delete.rawValue + XCUIKeyboardKey.delete.rawValue + "200")
        app.buttons["Done"].firstMatch.tap()
        shot("20-compose")
        app.buttons["generate"].tap()
        XCTAssertTrue(app.buttons["save"].waitForExistence(timeout: 90))
        sleep(1)
        shot("21-long")
        // Una nota a metà dello spartito porta al suo brano.
        let window = app.windows.firstMatch
        window.coordinate(withNormalizedOffset: CGVector(dx: 0.7, dy: 0.345)).tap()
        sleep(1)
        shot("22-map")
        window.coordinate(withNormalizedOffset: CGVector(dx: 0.45, dy: 0.25)).tap()
        sleep(1)
        shot("23-note")
    }

    @MainActor func testSettings() {
        let app = launch("-language", "english")
        XCTAssertTrue(app.buttons["Settings"].waitForExistence(timeout: 20))
        app.buttons["Settings"].tap()
        XCTAssertTrue(app.buttons["Disconnect Spotify"].waitForExistence(timeout: 5))
        shot("24-settings")
    }

    @MainActor func testFirstLaunch() {
        let app = launch("-new", "-language", "italian")
        let field = app.textFields["client"]
        XCTAssertTrue(field.waitForExistence(timeout: 20))
        shot("30-collega")
        app.swipeUp()
        field.tap()
        field.typeText("abc\n")
        app.swipeUp()
        app.buttons["connect"].tap()
        shot("31-errore")
    }

    @MainActor func testLargeText() {
        let app = XCUIApplication()
        app.launchArguments = ["-demo", "-language", "italian", "-UIPreferredContentSizeCategoryName", "UICTContentSizeCategoryAccessibilityL"]
        app.launch()
        pickSongs(app, "no", 2)
        shot("40-ricerca-grande")
        app.buttons["compose"].tap()
        XCTAssertTrue(app.buttons["generate"].waitForExistence(timeout: 5))
        shot("41-componi-grande")
        app.buttons["generate"].tap()
        XCTAssertTrue(app.buttons["save"].waitForExistence(timeout: 60))
        shot("42-pronta-grande")
    }
}
