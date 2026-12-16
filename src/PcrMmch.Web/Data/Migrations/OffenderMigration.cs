namespace PcrMmch.Web.Data.Migrations;

/// <summary>
/// Převod dosavadního volného textu „Přestupce“ na příjmení, jméno a datum narození (migrace 0.10.0).
/// Text je v té chvíli celý ve sloupci offender_surname (přejmenovaný offender_info). Rozdělí se jen jednoznačné tvary;
/// nejasné zůstávají celé v příjmení a zapíšou se do tabulky offender_migration_review (bez osobních údajů: případ,
/// ČJ, číslo předání, důvod), kterou po migraci vypíše příkaz <c>migrate</c>. Snímky předání a PDF protokoly se nemění.
///
/// Pravidla:
/// 1. Datum narození: právě jedno datum ve tvaru d. m. rrrr (volitelně s „nar.“, „narozen/a“, „*“), platné, rok 1900–dnes
///    → offender_birth_date; ze zbytku se odstraní spolu s oddělovači.
/// 2. Zbytek je jedno slovo (písmena, spojovník, apostrof) → příjmení.
/// 3. Zbytek jsou dvě slova a právě jedno je celé VELKÝMI písmeny → to je příjmení (uloží se „Novák“), druhé jméno.
/// 4. Cokoli jiného (např. „Jan Novák“ – pořadí nelze určit, víc slov, číslice, adresa) → nejasné, text zůstane
///    v příjmení (bez rozpoznaného data narození) a případ se zapíše k ruční kontrole.
/// </summary>
public static class OffenderMigration
{
    public const string UpSql = """
        CREATE TABLE offender_migration_review (
            case_id uuid PRIMARY KEY,
            case_number varchar(100) NOT NULL,
            handover_number varchar(40),
            reason varchar(200) NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now()
        );
        COMMENT ON TABLE offender_migration_review IS
            'Migrace 0.10.0: případy, u nichž se údaj o přestupci nepodařilo jednoznačně rozdělit (text zůstal v příjmení). Bez osobních údajů.';

        DO $mig$
        DECLARE
            r record;
            v text; rest text; m text[]; born date; toks text[]; n int;
            sur text; given text; reason text;
            letters constant text := '[A-Za-z\u00C0-\u00D6\u00D8-\u00F6\u00F8-\u017F]';
            word text;
        BEGIN
            word := '^' || letters || '+([-''’]' || letters || '+)*$';
            FOR r IN SELECT c.id, c.case_number, c.offender_surname AS txt, h.number AS hnum
                     FROM cases c LEFT JOIN handovers h ON h.case_id = c.id
            LOOP
                v := btrim(regexp_replace(r.txt, '\s+', ' ', 'g'));
                rest := v; born := NULL; reason := NULL; sur := NULL; given := NULL;

                -- 1) datum narození (právě jedno datum)
                IF (SELECT count(*) FROM regexp_matches(v, '\d{1,2}\.\s?\d{1,2}\.\s?\d{4}', 'g')) = 1 THEN
                    m := regexp_match(v, '(\d{1,2})\.\s?(\d{1,2})\.\s?(\d{4})');
                    BEGIN
                        born := make_date(m[3]::int, m[2]::int, m[1]::int);
                    EXCEPTION WHEN others THEN born := NULL;
                    END;
                    IF born IS NOT NULL AND (born < DATE '1900-01-01' OR born > current_date) THEN born := NULL; END IF;
                    IF born IS NOT NULL THEN
                        rest := regexp_replace(v, '[,;(]?\s*(nar\.?|narozen[aáý]?|\*)?\s*:?\s*\d{1,2}\.\s?\d{1,2}\.\s?\d{4}\s*\)?', ' ', 'i');
                        rest := btrim(regexp_replace(rest, '\s+', ' ', 'g'), ' ,;:-');
                    END IF;
                ELSIF v ~ '\d' THEN
                    reason := 'obsahuje číslice (ne jedno datum narození d. m. rrrr)';
                END IF;

                -- 2)–4) jméno a příjmení
                IF reason IS NULL THEN
                    toks := regexp_split_to_array(rest, ' ');
                    n := CASE WHEN rest = '' THEN 0 ELSE array_length(toks, 1) END;
                    IF n = 0 THEN
                        reason := 'bez jména';
                    ELSIF n = 1 AND toks[1] ~ word THEN
                        sur := toks[1];
                    ELSIF n = 2 AND toks[1] ~ word AND toks[2] ~ word THEN
                        IF upper(toks[1]) = toks[1] AND length(toks[1]) >= 2 AND upper(toks[2]) <> toks[2] THEN
                            sur := initcap(lower(toks[1])); given := toks[2];
                        ELSIF upper(toks[2]) = toks[2] AND length(toks[2]) >= 2 AND upper(toks[1]) <> toks[1] THEN
                            sur := initcap(lower(toks[2])); given := toks[1];
                        ELSE
                            reason := 'dvě slova – nelze určit, které je příjmení';
                        END IF;
                    ELSIF n > 2 THEN
                        reason := 'více než dvě slova nebo doplňující údaje';
                    ELSE
                        reason := 'neobvyklé znaky';
                    END IF;
                END IF;

                IF reason IS NULL THEN
                    UPDATE cases SET offender_surname = sur, offender_given_name = given, offender_birth_date = born WHERE id = r.id;
                ELSE
                    -- Nejasné: celý původní text zůstává v příjmení, nic se nerozděluje.
                    UPDATE cases SET offender_surname = v WHERE id = r.id AND offender_surname <> v;
                    INSERT INTO offender_migration_review (case_id, case_number, handover_number, reason)
                    VALUES (r.id, left(r.case_number, 100), r.hnum, reason);
                END IF;
            END LOOP;
        END
        $mig$;
        """;

    /// <summary>Zpět na jedno pole: „Jméno Příjmení, nar. d. m. rrrr“.</summary>
    public const string DownSql = """
        UPDATE cases SET offender_surname = left(btrim(concat_ws(' ', offender_given_name, offender_surname)
            || CASE WHEN offender_birth_date IS NULL THEN ''
                    ELSE ', nar. ' || to_char(offender_birth_date, 'FMDD. FMMM. YYYY') END), 1000);
        DROP TABLE IF EXISTS offender_migration_review;
        """;
}
