/* Own read-only metadata probe. No row values, remote access or database writes. */
DEFINE INPUT PARAMETER subject AS HANDLE NO-UNDO.
DEFINE INPUT PARAMETER phase AS CHARACTER NO-UNDO.
DEFINE INPUT PARAMETER owner AS HANDLE NO-UNDO.
DEFINE INPUT PARAMETER sequenceValue AS INTEGER NO-UNDO.
DEFINE VARIABLE stem AS CHARACTER NO-UNDO.
DEFINE VARIABLE tableIndex AS INTEGER NO-UNDO.
DEFINE VARIABLE fieldIndex AS INTEGER NO-UNDO.
DEFINE VARIABLE tableHandle AS HANDLE NO-UNDO.
DEFINE VARIABLE fieldHandle AS HANDLE NO-UNDO.
DEFINE VARIABLE ok AS LOGICAL NO-UNDO.
DEFINE STREAM metadata.
stem = "shape-" + ENTRY(2,SESSION:PARAMETER) + "-" + phase + "-" + STRING(owner) + "-" + STRING(subject) + "-" + STRING(sequenceValue).
ok = subject:WRITE-XMLSCHEMA("FILE",stem + ".xsd",FALSE,"UTF-8").
IF NOT ok THEN RETURN ERROR "Schema export failed".
OUTPUT STREAM metadata TO VALUE(stem + ".txt").
PUT STREAM metadata UNFORMATTED "SESSION|" ENTRY(2,SESSION:PARAMETER) SKIP.
PUT STREAM metadata UNFORMATTED "DATASET|" subject:NAME "|" STRING(subject) "|" subject:NUM-BUFFERS SKIP.
DO tableIndex = 1 TO subject:NUM-BUFFERS:
 tableHandle = subject:GET-BUFFER-HANDLE(tableIndex).
 PUT STREAM metadata UNFORMATTED "BUFFER|" tableIndex "|" tableHandle:NAME "|" STRING(tableHandle) "|" tableHandle:NUM-FIELDS SKIP.
 DO fieldIndex = 1 TO tableHandle:NUM-FIELDS:
  fieldHandle = tableHandle:BUFFER-FIELD(fieldIndex).
  PUT STREAM metadata UNFORMATTED "FIELD|" tableIndex "|" fieldIndex "|" fieldHandle:NAME "|" fieldHandle:DATA-TYPE "|" fieldHandle:EXTENT SKIP.
 END.
 IF VALID-HANDLE(tableHandle:DATA-SOURCE) THEN
  PUT STREAM metadata UNFORMATTED "MAP|" tableIndex "|" STRING(tableHandle:DATA-SOURCE) "|" STRING(tableHandle:DATA-SOURCE-COMPLETE-MAP) "|" STRING(tableHandle:ATTACHED-PAIRLIST) SKIP.
 ELSE PUT STREAM metadata UNFORMATTED "MAP|" tableIndex "|?|?|?" SKIP.
END.
PUT STREAM metadata UNFORMATTED "COMPLETE=YES" SKIP.
OUTPUT STREAM metadata CLOSE.
LOG-MANAGER:WRITE-MESSAGE("RAGSHAPE|" + phase + "|" + STRING(owner) + "|" + STRING(subject) + "|" + STRING(sequenceValue) + "|" + stem,"RAGSHAPE").
