#include <process.h>
#include <stdio.h>
#include <stdlib.h>

/* python3-dll-a passes an absolute output path. GNU dlltool otherwise embeds
   that entire path in temporary file names, exceeding Windows path limits. */
int main(int argc, char **argv)
{
    const char *tool = getenv("AI1300_REAL_DLLTOOL");
    if (!tool || !*tool) return 2;
    const char **args = calloc((size_t)argc + 3, sizeof(*args));
    if (!args) return 2;
    args[0] = tool;
    args[1] = "--temp-prefix";
    args[2] = "ai1300tmp";
    for (int i = 1; i < argc; i++) args[i + 2] = argv[i];
    int result = (int)_spawnv(_P_WAIT, tool, args);
    free(args);
    if (result < 0) { perror("dlltool"); return 2; }
    return result;
}
