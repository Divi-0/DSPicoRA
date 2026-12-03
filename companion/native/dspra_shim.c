/* DSPicoRA companion: flat C API over rcheevos rc_client. See dspra_shim.h. */
#include "dspra_shim.h"

#include "rc_client.h"
#include "rc_version.h"
#include "rc_client_internal.h"   /* client->game->runtime (memref walk) */
#include "rcheevos/rc_internal.h" /* rc_memrefs_t, rc_modified_memref_t */

#include <stdlib.h>
#include <string.h>

#define DSPRA_MAX_REQUESTS 64

typedef struct dspra_request_t {
  rc_client_server_callback_t callback;
  void* callback_data;
  int32_t id;   /* 0 = free slot */
} dspra_request_t;

struct dspra_t {
  rc_client_t* client;
  void* ctx;
  dspra_read_cb read;
  dspra_http_cb http;
  dspra_event_cb event;
  dspra_log_cb log;
  dspra_done_cb done;
  dspra_entries_cb entries;
  dspra_request_t requests[DSPRA_MAX_REQUESTS];
  int32_t next_request_id;
};

static dspra_t* self_of(const rc_client_t* client) {
  return (dspra_t*)rc_client_get_userdata(client);
}

static uint32_t RC_CCONV shim_read(uint32_t address, uint8_t* buffer, uint32_t num_bytes, rc_client_t* client) {
  dspra_t* self = self_of(client);
  return self && self->read ? self->read(self->ctx, address, buffer, num_bytes) : 0;
}

static void RC_CCONV shim_server_call(const rc_api_request_t* request, rc_client_server_callback_t callback,
                                      void* callback_data, rc_client_t* client) {
  dspra_t* self = self_of(client);
  int i;
  rc_api_server_response_t response;

  for (i = 0; i < DSPRA_MAX_REQUESTS; ++i) {
    if (self->requests[i].id == 0) {
      int32_t id = ++self->next_request_id;
      if (id <= 0)
        id = self->next_request_id = 1;
      self->requests[i].id = id;
      self->requests[i].callback = callback;
      self->requests[i].callback_data = callback_data;
      self->http(self->ctx, id, request->url, request->post_data, request->content_type);
      return;
    }
  }

  /* too many requests in flight: fail this one as a client error so rc_client can retry it */
  memset(&response, 0, sizeof(response));
  response.body = "";
  response.http_status_code = RC_API_SERVER_RESPONSE_RETRYABLE_CLIENT_ERROR;
  callback(&response, callback_data);
}

static void RC_CCONV shim_log(const char* message, const rc_client_t* client) {
  dspra_t* self = self_of(client);
  if (self && self->log)
    self->log(self->ctx, message);
}

static void copy_display(char* dst, const char* src, size_t size) {
  strncpy(dst, src ? src : "", size - 1);
  dst[size - 1] = '\0';
}

static void RC_CCONV shim_event(const rc_client_event_t* event, rc_client_t* client) {
  dspra_t* self = self_of(client);
  dspra_event_t e;
  dspra_scoreboard_t sb;
  dspra_lb_entry_t* top = NULL;
  if (!self || !self->event)
    return;

  memset(&e, 0, sizeof(e));
  e.type = event->type;
  if (event->achievement) {
    e.title = event->achievement->title;
    e.description = event->achievement->description;
    e.badge_url = event->achievement->badge_url;
    e.text = event->achievement->measured_progress;
    e.id = event->achievement->id;
    e.points = event->achievement->points;
    e.measured_percent = event->achievement->measured_percent;
  }
  else if (event->leaderboard) {
    e.title = event->leaderboard->title;
    e.description = event->leaderboard->description;
    e.text = event->leaderboard->tracker_value;
    e.id = event->leaderboard->id;
    if (event->leaderboard_scoreboard) {
      const rc_client_leaderboard_scoreboard_t* s = event->leaderboard_scoreboard;
      uint32_t i;
      memset(&sb, 0, sizeof(sb));
      sb.leaderboard_id = s->leaderboard_id;
      copy_display(sb.submitted_score, s->submitted_score, sizeof(sb.submitted_score));
      copy_display(sb.best_score, s->best_score, sizeof(sb.best_score));
      sb.new_rank = s->new_rank;
      sb.num_entries = s->num_entries;
      if (s->num_top_entries > 0 && s->top_entries)
        top = (dspra_lb_entry_t*)calloc(s->num_top_entries, sizeof(dspra_lb_entry_t));
      if (top) {
        for (i = 0; i < s->num_top_entries; ++i) {
          top[i].user = s->top_entries[i].username;
          copy_display(top[i].display, s->top_entries[i].score, sizeof(top[i].display));
          top[i].rank = s->top_entries[i].rank;
          top[i].index = i + 1;
        }
        sb.top_entries = top;
        sb.num_top_entries = s->num_top_entries;
      }
      e.scoreboard = &sb;
    }
  }
  else if (event->leaderboard_tracker) {
    e.text = event->leaderboard_tracker->display;
    e.id = event->leaderboard_tracker->id;
  }
  else if (event->server_error) {
    e.title = event->server_error->api;
    e.text = event->server_error->error_message;
    e.id = event->server_error->related_id;
  }
  else if (event->subset) {
    e.title = event->subset->title;
    e.badge_url = event->subset->badge_url;
    e.id = event->subset->id;
  }
  self->event(self->ctx, &e);
  free(top);
}

static void RC_CCONV shim_done(int result, const char* error_message, rc_client_t* client, void* userdata) {
  dspra_t* self = self_of(client);
  if (self && self->done)
    self->done(self->ctx, (int32_t)(intptr_t)userdata, result, error_message);
}

int32_t dspra_shim_version(void) { return DSPRA_SHIM_VERSION; }

const char* dspra_rcheevos_version(void) { return RCHEEVOS_VERSION_STRING; }

dspra_t* dspra_create(void* ctx, dspra_read_cb read, dspra_http_cb http, dspra_event_cb event, dspra_log_cb log,
                      dspra_done_cb done) {
  dspra_t* self = (dspra_t*)calloc(1, sizeof(dspra_t));
  if (!self)
    return NULL;

  self->ctx = ctx;
  self->read = read;
  self->http = http;
  self->event = event;
  self->log = log;
  self->done = done;

  self->client = rc_client_create(shim_read, shim_server_call);
  if (!self->client) {
    free(self);
    return NULL;
  }
  rc_client_set_userdata(self->client, self);
  rc_client_set_event_handler(self->client, shim_event);
  rc_client_enable_logging(self->client, RC_CLIENT_LOG_LEVEL_INFO, shim_log);
  rc_client_set_hardcore_enabled(self->client, 0); /* starts in Casual; the companion sets the mode (dspra_set_hardcore) */
  return self;
}

void dspra_destroy(dspra_t* self) {
  if (!self)
    return;
  rc_client_destroy(self->client);
  free(self);
}

void dspra_http_complete(dspra_t* self, int32_t req_id, int32_t http_status, const char* body, int32_t body_length) {
  int i;
  for (i = 0; i < DSPRA_MAX_REQUESTS; ++i) {
    if (self->requests[i].id == req_id) {
      rc_api_server_response_t response;
      rc_client_server_callback_t callback = self->requests[i].callback;
      void* callback_data = self->requests[i].callback_data;
      self->requests[i].id = 0; /* free before the callback: it may start a new request */

      response.body = body ? body : "";
      response.body_length = body ? (size_t)body_length : 0;
      response.http_status_code = http_status;
      callback(&response, callback_data);
      return;
    }
  }
}

int32_t dspra_user_agent_clause(dspra_t* self, char* buffer, int32_t size) {
  return (int32_t)rc_client_get_user_agent_clause(self->client, buffer, (size_t)size);
}

void dspra_set_host(dspra_t* self, const char* host) { rc_client_set_host(self->client, host); }

void dspra_set_hardcore(dspra_t* self, int32_t enabled) { rc_client_set_hardcore_enabled(self->client, enabled); }

void dspra_login_password(dspra_t* self, const char* username, const char* password) {
  rc_client_begin_login_with_password(self->client, username, password, shim_done, (void*)(intptr_t)DSPRA_OP_LOGIN);
}

void dspra_login_token(dspra_t* self, const char* username, const char* token) {
  rc_client_begin_login_with_token(self->client, username, token, shim_done, (void*)(intptr_t)DSPRA_OP_LOGIN);
}

void dspra_logout(dspra_t* self) { rc_client_logout(self->client); }

int32_t dspra_get_user(dspra_t* self, dspra_user_t* out) {
  const rc_client_user_t* user = rc_client_get_user_info(self->client);
  if (!user)
    return 0;
  out->display_name = user->display_name;
  out->username = user->username;
  out->token = user->token;
  out->score = user->score;
  out->score_softcore = user->score_softcore;
  return 1;
}

void dspra_load_game(dspra_t* self, const char* hash) {
  rc_client_begin_load_game(self->client, hash, shim_done, (void*)(intptr_t)DSPRA_OP_LOAD_GAME);
}

void dspra_unload_game(dspra_t* self) { rc_client_unload_game(self->client); }

int32_t dspra_get_game(dspra_t* self, dspra_game_t* out) {
  const rc_client_game_t* game = rc_client_get_game_info(self->client);
  rc_client_user_game_summary_t summary;
  if (!game || !rc_client_is_game_loaded(self->client))
    return 0;
  memset(&summary, 0, sizeof(summary));
  rc_client_get_user_game_summary(self->client, &summary);
  out->title = game->title;
  out->hash = game->hash;
  out->badge_url = game->badge_url;
  out->id = game->id;
  out->console_id = game->console_id;
  out->num_achievements = summary.num_core_achievements;
  out->num_unlocked = summary.num_unlocked_achievements;
  out->points_core = summary.points_core;
  out->points_unlocked = summary.points_unlocked;
  out->num_unsupported = summary.num_unsupported_achievements;
  return 1;
}

/* The achievement's index in its game's subsets, counted across all subsets in order. The server sends each set
 * sorted by display order (then id), and rc_client keeps that order in subset->achievements, which the list's
 * entries point into (public_ is the first member of rc_client_achievement_info_t). */
static uint32_t dspra_display_order(const rc_client_t* client, const rc_client_achievement_t* ach) {
  const rc_client_subset_info_t* subset;
  uint32_t base = 0;
  if (!client->game)
    return 0;
  for (subset = client->game->subsets; subset; subset = subset->next) {
    const rc_client_achievement_info_t* first = subset->achievements;
    const uint32_t n = subset->public_.num_achievements;
    const rc_client_achievement_info_t* info = (const rc_client_achievement_info_t*)ach;
    if (first && info >= first && info < first + n)
      return base + (uint32_t)(info - first);
    base += n;
  }
  return base; /* not found: after everything */
}

int32_t dspra_get_achievements(dspra_t* self, dspra_achievement_t* out, int32_t max) {
  rc_client_achievement_list_t* list = rc_client_create_achievement_list(self->client,
      RC_CLIENT_ACHIEVEMENT_CATEGORY_CORE_AND_UNOFFICIAL, RC_CLIENT_ACHIEVEMENT_LIST_GROUPING_LOCK_STATE);
  int32_t count = 0;
  uint32_t b, a;
  if (!list)
    return 0;

  for (b = 0; b < list->num_buckets; ++b) {
    const rc_client_achievement_bucket_t* bucket = &list->buckets[b];
    for (a = 0; a < bucket->num_achievements; ++a, ++count) {
      const rc_client_achievement_t* ach = bucket->achievements[a];
      dspra_achievement_t* o;
      if (count >= max)
        continue;
      o = &out[count];
      o->title = ach->title;
      o->description = ach->description;
      o->badge_url = ach->badge_url;
      o->badge_locked_url = ach->badge_locked_url;
      o->id = ach->id;
      o->points = ach->points;
      o->state = ach->state;
      o->category = ach->category;
      o->bucket = ach->bucket;
      o->unlocked = ach->unlocked;
      o->measured_percent = ach->measured_percent;
      memcpy(o->measured_progress, ach->measured_progress, sizeof(o->measured_progress));
      o->measured_progress[sizeof(o->measured_progress) - 1] = '\0';
      o->display_order = dspra_display_order(self->client, ach);
      o->type = ach->type;
      o->rarity = ach->rarity;
      o->rarity_hardcore = ach->rarity_hardcore;
      o->unlock_time = (int64_t)ach->unlock_time;
    }
  }

  /* the strings point into the game data, not the list, so they stay valid until the game is unloaded */
  rc_client_destroy_achievement_list(list);
  return count;
}

/* The leaderboard's index in its game's subsets, as dspra_display_order does it for achievements. */
static uint32_t dspra_leaderboard_order(const rc_client_t* client, const rc_client_leaderboard_t* lb) {
  const rc_client_subset_info_t* subset;
  uint32_t base = 0;
  if (!client->game)
    return 0;
  for (subset = client->game->subsets; subset; subset = subset->next) {
    const rc_client_leaderboard_info_t* first = subset->leaderboards;
    const uint32_t n = subset->public_.num_leaderboards;
    const rc_client_leaderboard_info_t* info = (const rc_client_leaderboard_info_t*)lb;
    if (first && info >= first && info < first + n)
      return base + (uint32_t)(info - first);
    base += n;
  }
  return base;
}

int32_t dspra_get_leaderboards(dspra_t* self, dspra_leaderboard_t* out, int32_t max) {
  rc_client_leaderboard_list_t* list;
  int32_t count = 0;
  uint32_t b, l;
  if (!rc_client_is_game_loaded(self->client))
    return 0;
  list = rc_client_create_leaderboard_list(self->client, RC_CLIENT_LEADERBOARD_LIST_GROUPING_NONE);
  if (!list)
    return 0;

  for (b = 0; b < list->num_buckets; ++b) {
    const rc_client_leaderboard_bucket_t* bucket = &list->buckets[b];
    for (l = 0; l < bucket->num_leaderboards; ++l, ++count) {
      const rc_client_leaderboard_t* lb = bucket->leaderboards[l];
      dspra_leaderboard_t* o;
      if (count >= max)
        continue;
      o = &out[count];
      o->title = lb->title;
      o->description = lb->description;
      o->tracker_value = lb->tracker_value ? lb->tracker_value : "";
      o->id = lb->id;
      o->state = lb->state;
      o->format = lb->format;
      o->lower_is_better = lb->lower_is_better;
      o->display_order = dspra_leaderboard_order(self->client, lb);
    }
  }

  /* as with achievements: the strings live in the game data */
  rc_client_destroy_leaderboard_list(list);
  return count;
}

void dspra_set_entries_callback(dspra_t* self, dspra_entries_cb callback) { self->entries = callback; }

static void RC_CCONV shim_entries(int result, const char* error_message, rc_client_leaderboard_entry_list_t* list,
                                  rc_client_t* client, void* userdata) {
  dspra_t* self = self_of(client);
  const int32_t req_id = (int32_t)(intptr_t)userdata;
  dspra_lb_entry_t* rows = NULL;
  uint32_t i, n = 0;

  if (self && self->entries) {
    if (result == RC_OK && list) {
      n = list->num_entries;
      if (n > 0) {
        rows = (dspra_lb_entry_t*)calloc(n, sizeof(dspra_lb_entry_t));
        if (!rows) {
          result = RC_OUT_OF_MEMORY;
          error_message = rc_error_str(RC_OUT_OF_MEMORY);
          n = 0;
        }
      }
      for (i = 0; rows && i < n; ++i) {
        rows[i].user = list->entries[i].user;
        copy_display(rows[i].display, list->entries[i].display, sizeof(rows[i].display));
        rows[i].submitted = (int64_t)list->entries[i].submitted;
        rows[i].rank = list->entries[i].rank;
        rows[i].index = list->entries[i].index;
      }
    }
    self->entries(self->ctx, req_id, result, error_message, rows, (int32_t)n,
                  (result == RC_OK && list) ? list->total_entries : 0,
                  (result == RC_OK && list) ? list->user_index : -1);
  }
  free(rows);
  if (list)
    rc_client_destroy_leaderboard_entry_list(list);
}

void dspra_fetch_leaderboard_entries(dspra_t* self, int32_t req_id, uint32_t leaderboard_id, uint32_t first, uint32_t count) {
  rc_client_begin_fetch_leaderboard_entries(self->client, leaderboard_id, first, count, shim_entries,
                                            (void*)(intptr_t)req_id);
}

void dspra_fetch_leaderboard_entries_around_user(dspra_t* self, int32_t req_id, uint32_t leaderboard_id, uint32_t count) {
  rc_client_begin_fetch_leaderboard_entries_around_user(self->client, leaderboard_id, count, shim_entries,
                                                        (void*)(intptr_t)req_id);
}

int32_t dspra_get_rich_presence(dspra_t* self, char* buffer, int32_t size) {
  if (!rc_client_has_rich_presence(self->client))
    return 0;
  return (int32_t)rc_client_get_rich_presence_message(self->client, buffer, (size_t)size);
}

/* ----- memref walk ----- */

typedef struct memref_index_t {
  const rc_memref_t** items;
  int32_t count;
} memref_index_t;

static int32_t find_memref(const memref_index_t* index, const rc_memref_t* memref) {
  int32_t i;
  for (i = 0; i < index->count; ++i)
    if (index->items[i] == memref)
      return i;
  return -1;
}

int32_t dspra_get_memrefs(dspra_t* self, dspra_memref_t* out, int32_t max) {
  rc_client_t* client = self->client;
  rc_memrefs_t* memrefs;
  const rc_memref_list_t* list;
  const rc_modified_memref_list_t* mlist;
  memref_index_t index;
  int32_t total = 0, n = 0;

  if (!client->game || !client->game->runtime.memrefs)
    return 0;
  memrefs = client->game->runtime.memrefs;

  for (list = &memrefs->memrefs; list; list = list->next)
    total += list->count;
  for (mlist = &memrefs->modified_memrefs; mlist; mlist = mlist->next)
    total += mlist->count;
  if (total == 0)
    return 0;

  index.items = (const rc_memref_t**)malloc(sizeof(rc_memref_t*) * (size_t)total);
  if (!index.items)
    return 0;
  index.count = 0;

  for (list = &memrefs->memrefs; list; list = list->next) {
    uint16_t i;
    for (i = 0; i < list->count; ++i) {
      const rc_memref_t* m = &list->items[i];
      index.items[index.count++] = m;
      if (n < max) {
        dspra_memref_t* o = &out[n];
        memset(o, 0, sizeof(*o));
        o->kind = DSPRA_MEMREF_PLAIN;
        o->address = m->address;
        o->size = m->value.size;
        o->value_type = m->value.type;
        o->parent = -1;
        o->modifier_memref = -1;
      }
      ++n;
    }
  }

  for (mlist = &memrefs->modified_memrefs; mlist; mlist = mlist->next) {
    uint16_t i;
    for (i = 0; i < mlist->count; ++i) {
      const rc_modified_memref_t* m = &mlist->items[i];
      index.items[index.count++] = &m->memref;
      if (n < max) {
        dspra_memref_t* o = &out[n];
        memset(o, 0, sizeof(*o));
        o->kind = DSPRA_MEMREF_MODIFIED;
        o->address = m->memref.address;
        o->size = m->memref.value.size;
        o->value_type = m->memref.value.type;
        o->parent_operand_type = m->parent.type;
        o->parent = rc_operand_is_memref(&m->parent) ? find_memref(&index, m->parent.value.memref) : -1;
        o->modifier_type = m->modifier_type;
        o->modifier_operand_type = m->modifier.type;
        o->modifier_memref = rc_operand_is_memref(&m->modifier) ? find_memref(&index, m->modifier.value.memref) : -1;
        o->modifier_const = (m->modifier.type == RC_OPERAND_CONST) ? m->modifier.value.num : 0;
      }
      ++n;
    }
  }

  free((void*)index.items);
  return n;
}

void dspra_do_frame(dspra_t* self) { rc_client_do_frame(self->client); }

void dspra_idle(dspra_t* self) { rc_client_idle(self->client); }

void dspra_reset(dspra_t* self) { rc_client_reset(self->client); }
