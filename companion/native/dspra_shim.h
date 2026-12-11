/* DSPicoRA companion: flat C API over rcheevos rc_client, for P/Invoke from C#.
 *
 * Why a shim instead of calling rc_client directly from C#:
 *  - rc_client's callbacks pass internal pointers (server callback + data); the shim keeps them and hands C# an id.
 *  - The companion needs the game's memory references (incl. AddAddress chains) to build the DS watch list. rc_client
 *    has no public call for that, so the shim walks rcheevos internals. rcheevos is pinned (v12.5.0) for that reason.
 *  - All structs below are defined here, with fields ordered pointers first, so the C# side has one simple layout.
 *
 * Threading: call everything from one thread (the companion's engine thread). Callbacks run on that thread, from
 * inside the dspra_* call that caused them.
 */
#ifndef DSPRA_SHIM_H
#define DSPRA_SHIM_H

#include <stdint.h>

#ifdef _WIN32
  #define DSPRA_API __declspec(dllexport)
  #define DSPRA_CC __cdecl
#else
  #define DSPRA_API __attribute__((visibility("default")))
  #define DSPRA_CC
#endif

#ifdef __cplusplus
extern "C" {
#endif

#define DSPRA_SHIM_VERSION 10

typedef struct dspra_t dspra_t;

/* One leaderboard entry: a row of a fetched entry list, or one of a scoreboard's top entries (submitted 0 there). */
typedef struct dspra_lb_entry_t {
  const char* user;           /* display name */
  char display[24];           /* the score, formatted as the leaderboard formats it */
  int64_t submitted;          /* unix seconds, 0 if unknown */
  uint32_t rank;
  uint32_t index;             /* 1-based position in the list (ties share a rank, not an index) */
} dspra_lb_entry_t;

/* The server's answer to a leaderboard submit (RC_CLIENT_EVENT_LEADERBOARD_SCOREBOARD). Valid inside the event only. */
typedef struct dspra_scoreboard_t {
  const dspra_lb_entry_t* top_entries;
  char submitted_score[24];
  char best_score[24];
  uint32_t leaderboard_id;
  uint32_t new_rank;
  uint32_t num_entries;
  uint32_t num_top_entries;
} dspra_scoreboard_t;

/* Operations reported through dspra_done_cb. */
enum { DSPRA_OP_LOGIN = 1, DSPRA_OP_LOAD_GAME = 2 };

typedef uint32_t (DSPRA_CC *dspra_read_cb)(void* ctx, uint32_t address, uint8_t* buffer, uint32_t num_bytes);
/* An HTTP request: answer it later (any time, same thread) with dspra_http_complete(req_id, ...). post may be NULL (GET). */
typedef void (DSPRA_CC *dspra_http_cb)(void* ctx, int32_t req_id, const char* url, const char* post, const char* content_type);
typedef void (DSPRA_CC *dspra_log_cb)(void* ctx, const char* message);
typedef void (DSPRA_CC *dspra_done_cb)(void* ctx, int32_t op, int32_t result, const char* error_message);

typedef struct dspra_event_t {
  const char* title;          /* achievement or leaderboard title */
  const char* description;
  const char* badge_url;
  const char* text;           /* measured progress, tracker display or server error message */
  uint32_t type;              /* RC_CLIENT_EVENT_* */
  uint32_t id;                /* achievement, leaderboard or tracker id */
  uint32_t points;
  float measured_percent;
  /* shim version 4: set for RC_CLIENT_EVENT_LEADERBOARD_SCOREBOARD only */
  const dspra_scoreboard_t* scoreboard;
} dspra_event_t;

typedef void (DSPRA_CC *dspra_event_cb)(void* ctx, const dspra_event_t* event);

typedef struct dspra_user_t {
  const char* display_name;
  const char* username;
  const char* token;
  uint32_t score;
  uint32_t score_softcore;
} dspra_user_t;

typedef struct dspra_game_t {
  const char* title;
  const char* hash;
  const char* badge_url;
  uint32_t id;
  uint32_t console_id;
  uint32_t num_achievements;
  uint32_t num_unlocked;
  uint32_t points_core;
  uint32_t points_unlocked;
  uint32_t num_unsupported;
} dspra_game_t;

typedef struct dspra_achievement_t {
  const char* title;
  const char* description;
  const char* badge_url;
  const char* badge_locked_url;
  uint32_t id;
  uint32_t points;
  uint32_t state;             /* RC_CLIENT_ACHIEVEMENT_STATE_* */
  uint32_t category;          /* RC_CLIENT_ACHIEVEMENT_CATEGORY_* */
  uint32_t bucket;            /* RC_CLIENT_ACHIEVEMENT_BUCKET_* */
  uint32_t unlocked;          /* RC_CLIENT_ACHIEVEMENT_UNLOCKED_* */
  float measured_percent;
  char measured_progress[24];
  /* shim version 3: what the RA site's sort orders and rows need */
  uint32_t display_order;     /* position in the set as the server sent it (RA's display order, then id) */
  uint32_t type;              /* RC_CLIENT_ACHIEVEMENT_TYPE_* */
  float rarity;               /* percent of players who unlocked it (any mode); 100 if the server sent none */
  float rarity_hardcore;      /* percent of players who unlocked it in hardcore */
  int64_t unlock_time;        /* unix seconds of the unlock in the current mode, 0 if locked */
  /* shim version 9 */
  uint32_t subset_id;         /* the achievement set it belongs to (dspra_subset_t.id) */
} dspra_achievement_t;

/* shim version 4: one leaderboard of the loaded game (rc_client_leaderboard_t plus its place in the set) */
typedef struct dspra_leaderboard_t {
  const char* title;
  const char* description;
  const char* tracker_value;  /* the running attempt's value, "" when none */
  uint32_t id;
  uint32_t state;             /* RC_CLIENT_LEADERBOARD_STATE_* (DISABLED: this client can't evaluate it) */
  uint32_t format;            /* RC_CLIENT_LEADERBOARD_FORMAT_* */
  uint32_t lower_is_better;
  uint32_t display_order;     /* position in the set as the server sent it (RA's display order, then id) */
  /* shim version 9 */
  uint32_t subset_id;         /* the achievement set it belongs to (dspra_subset_t.id) */
} dspra_leaderboard_t;

/* shim version 9: one achievement set of the loaded game, in rc_client's order (the core set first, then the subsets
 * as the server sent them). The server's "achievementsets" answer carries every set the game's hash loads. */
enum { DSPRA_SET_CORE = 0, DSPRA_SET_BONUS = 1, DSPRA_SET_SPECIALTY = 2, DSPRA_SET_EXCLUSIVE = 3 };
typedef struct dspra_subset_t {
  const char* title;          /* the server's set title; "" for the core set, which has none */
  const char* badge_url;
  uint32_t id;                /* the achievement set id */
  uint32_t game_id;           /* the RA game the set's achievements belong to (a subset has its own) */
  uint32_t type;              /* DSPRA_SET_* */
  uint32_t num_achievements;
  uint32_t num_leaderboards;
} dspra_subset_t;

/* The answer to dspra_fetch_leaderboard_entries(_around_user), with the req_id the caller chose. result is RC_OK (0) or
 * an rcheevos error with error_message; entries (num_entries of them) are valid inside the callback only. user_index is
 * the logged-in user's row in entries, -1 if not among them. */
typedef void (DSPRA_CC *dspra_entries_cb)(void* ctx, int32_t req_id, int32_t result, const char* error_message,
                                          const dspra_lb_entry_t* entries, int32_t num_entries, uint32_t total_entries,
                                          int32_t user_index);

/* One memory reference of the loaded game. Plain memrefs come first, then modified memrefs (in rcheevos order, so a
 * parent always has a lower index than its children). */
enum { DSPRA_MEMREF_PLAIN = 0, DSPRA_MEMREF_MODIFIED = 1 };
typedef struct dspra_memref_t {
  uint32_t kind;              /* DSPRA_MEMREF_* */
  uint32_t address;           /* plain: RA address (DS: 0x02000000 + address for main RAM) */
  uint32_t size;              /* RC_MEMSIZE_* of the memref */
  uint32_t value_type;        /* RC_VALUE_TYPE_*; plain memrefs with NONE are not read */
  /* modified only: */
  /* A {recall} operand that holds a memref (rcheevos copies the Remember's operand into it while parsing) is reported
   * as that memref: its index, and the access type it reads it with (RC_OPERAND_ADDRESS, _DELTA, ...). */
  int32_t parent;             /* index of the parent memref, -1 if the parent isn't a memref */
  uint32_t parent_operand_type;   /* RC_OPERAND_* of the parent operand */
  uint32_t modifier_type;     /* RC_OPERATOR_* (RC_OPERATOR_INDIRECT_READ for AddAddress) */
  uint32_t modifier_operand_type; /* RC_OPERAND_* */
  int32_t modifier_memref;    /* index if the modifier is a memref, else -1 */
  uint32_t modifier_const;    /* the modifier's value if it is a constant */
  uint32_t parent_const;      /* the parent's value if it is a constant (an AddSource chain that starts with one) */
  /* 1: something rc_client evaluates now reads it: an active achievement, a leaderboard rc_client processes in this
   * mode, or rich presence (directly, or as the parent or modifier of such a memref). rc_client still reads the
   * others every frame, but nothing looks at their values (achievements already unlocked, for instance). */
  uint32_t in_use;
  /* shim version 8, modified only: the RC_MEMSIZE_* the parent and the modifier operand read their memref with. A
   * memref is shared by reads of one address in different sizes (rc_memref_shared_size), so this, not the memref's
   * size, is the size of the value the operand uses: a pointer read as 24 bits sits in a 32-bit memref. */
  uint32_t parent_size;
  uint32_t modifier_size;
} dspra_memref_t;

/* shim version 7: one thing rc_client evaluates as a whole, and the memrefs it reads. */
enum { DSPRA_UNIT_ACHIEVEMENT = 0, DSPRA_UNIT_LEADERBOARD = 1, DSPRA_UNIT_RICH_PRESENCE = 2 };
typedef struct dspra_unit_t {
  uint32_t kind;              /* DSPRA_UNIT_* */
  uint32_t id;                /* achievement or leaderboard id; 0 for rich presence */
  int32_t first;              /* its memref indices: the memrefs list of dspra_get_units, from first */
  int32_t count;
} dspra_unit_t;

/* shim version 7: the group of the watch list a unit's memrefs come in (-1: none) */
typedef struct dspra_unit_group_t {
  uint32_t kind;              /* DSPRA_UNIT_* */
  uint32_t id;
  int32_t group;
} dspra_unit_group_t;

/* A memory read rc_client made: RA address and RC_MEMSIZE_* of the memref. */
typedef struct dspra_read_t {
  uint32_t address;
  uint32_t size;
} dspra_read_t;

DSPRA_API int32_t DSPRA_CC dspra_shim_version(void);
DSPRA_API const char* DSPRA_CC dspra_rcheevos_version(void);

DSPRA_API dspra_t* DSPRA_CC dspra_create(void* ctx, dspra_read_cb read, dspra_http_cb http, dspra_event_cb event,
                                         dspra_log_cb log, dspra_done_cb done);
DSPRA_API void DSPRA_CC dspra_destroy(dspra_t* self);

DSPRA_API void DSPRA_CC dspra_http_complete(dspra_t* self, int32_t req_id, int32_t http_status, const char* body,
                                            int32_t body_length);
DSPRA_API int32_t DSPRA_CC dspra_user_agent_clause(dspra_t* self, char* buffer, int32_t size);
DSPRA_API void DSPRA_CC dspra_set_host(dspra_t* self, const char* host);
DSPRA_API void DSPRA_CC dspra_set_hardcore(dspra_t* self, int32_t enabled);

DSPRA_API void DSPRA_CC dspra_login_password(dspra_t* self, const char* username, const char* password);
DSPRA_API void DSPRA_CC dspra_login_token(dspra_t* self, const char* username, const char* token);
DSPRA_API void DSPRA_CC dspra_logout(dspra_t* self);
DSPRA_API int32_t DSPRA_CC dspra_get_user(dspra_t* self, dspra_user_t* out);

DSPRA_API void DSPRA_CC dspra_load_game(dspra_t* self, const char* hash);
DSPRA_API void DSPRA_CC dspra_unload_game(dspra_t* self);
DSPRA_API int32_t DSPRA_CC dspra_get_game(dspra_t* self, dspra_game_t* out);
/* Fills up to max entries (core and unofficial); returns the total count. */
DSPRA_API int32_t DSPRA_CC dspra_get_achievements(dspra_t* self, dspra_achievement_t* out, int32_t max);
/* Fills up to max entries (every leaderboard the server didn't hide); returns the total count. */
DSPRA_API int32_t DSPRA_CC dspra_get_leaderboards(dspra_t* self, dspra_leaderboard_t* out, int32_t max);
/* Fills up to max entries (the loaded game's achievement sets, core first); returns the total count (0 without a game). */
DSPRA_API int32_t DSPRA_CC dspra_get_subsets(dspra_t* self, dspra_subset_t* out, int32_t max);
/* Leaderboard entries from the server (r=lbinfo). Answers come through the callback set here, on the calling thread,
 * once the HTTP answer is passed to dspra_http_complete. */
DSPRA_API void DSPRA_CC dspra_set_entries_callback(dspra_t* self, dspra_entries_cb callback);
/* count entries from rank position first (1-based) */
DSPRA_API void DSPRA_CC dspra_fetch_leaderboard_entries(dspra_t* self, int32_t req_id, uint32_t leaderboard_id,
                                                        uint32_t first, uint32_t count);
/* count entries centred on the logged-in user */
DSPRA_API void DSPRA_CC dspra_fetch_leaderboard_entries_around_user(dspra_t* self, int32_t req_id, uint32_t leaderboard_id,
                                                                    uint32_t count);
DSPRA_API int32_t DSPRA_CC dspra_get_rich_presence(dspra_t* self, char* buffer, int32_t size);
/* Fills up to max entries; returns the total count (0 without a game). */
DSPRA_API int32_t DSPRA_CC dspra_get_memrefs(dspra_t* self, dspra_memref_t* out, int32_t max);
/* The addresses the last frame read for the AddAddress memrefs the last dspra_get_memrefs reported as not in use
 * (their pointer's value this frame plus the offset). Fills up to max; returns the total count (0 without a game, or
 * when the game changed since that dspra_get_memrefs). */
DSPRA_API int32_t DSPRA_CC dspra_get_unused_pointer_reads(dspra_t* self, dspra_read_t* out, int32_t max);

/* The units rc_client evaluates now (active achievements, leaderboards when the mode processes them, rich presence),
 * each with the indices (as dspra_get_memrefs gives them) of every memref it reads, its pointers' memrefs included.
 * Fills up to max units and up to max_memrefs indices; returns the unit count, *total_memrefs the index count. */
DSPRA_API int32_t DSPRA_CC dspra_get_units(dspra_t* self, dspra_unit_t* units, int32_t max, int32_t* memrefs,
                                           int32_t max_memrefs, int32_t* total_memrefs);
/* Evaluate by group from now on (dspra_do_group_frame): each unit is evaluated when its group arrives, with the values of
 * that group's sample. A unit not listed (or with group -1) isn't evaluated, except rich presence, which runs in every
 * frame. count 0 goes back to dspra_do_frame. Returns 1 if set. Loading, unloading or resetting the game clears it. */
DSPRA_API int32_t DSPRA_CC dspra_set_groups(dspra_t* self, const dspra_unit_group_t* units, int32_t count,
                                            int32_t group_count);
/* A group's payload is in the shadow: update its memrefs (group 0 also those in no group) from the read callback and
 * evaluate its achievements and leaderboards, as `frames` frames (the VBlanks since its last sample: the first with the
 * new values, the others with the same ones, so hit counts follow the game's frames). Without groups: dspra_do_frame. */
DSPRA_API void DSPRA_CC dspra_do_group_frame(dspra_t* self, int32_t group, uint32_t frames);
/* dspra_do_group_frame in two steps, so the caller can look at the reads between them. dspra_update_group updates the
 * group's memrefs from the read callback; it returns 0 when the group isn't evaluated by itself (no groups, another
 * game, waiting for a reset): then dspra_do_frame. dspra_evaluate_group then evaluates the group with them and keeps
 * them as its last sample. Leaving it out drops the sample: the group's next update compares with the one before. */
DSPRA_API int32_t DSPRA_CC dspra_update_group(dspra_t* self, int32_t group);
DSPRA_API void DSPRA_CC dspra_evaluate_group(dspra_t* self, int32_t group, uint32_t frames);
/* Takes a sample without evaluating it: the group's memrefs (without groups, or for a group that isn't evaluated by
 * itself: every memref of the game) take the read callback's values and keep them as the last sample. For the first
 * sample after a game start: rcheevos starts every memref at 0, so without it a delta (or prior) compares the first real
 * value with 0, and a pointer read with its delta (I:d0x...) leads behind 0, where the DS sent nothing. Returns 0 when
 * there is no game to sample or it waits for a reset. */
DSPRA_API int32_t DSPRA_CC dspra_prime_group(dspra_t* self, int32_t group);

DSPRA_API void DSPRA_CC dspra_do_frame(dspra_t* self);
DSPRA_API void DSPRA_CC dspra_idle(dspra_t* self);
DSPRA_API void DSPRA_CC dspra_reset(dspra_t* self);

#ifdef __cplusplus
}
#endif

#endif
