# Running the Application on DevContainer for Local Development

Hot reloading is configured in both frontend and backend so developers can see the effects of the code changes almost instantly without having to completely restart the application. This significantly speeds up the development process.

## Pre-requisite

Ensure `Docker` and `Dev Containers` extenion (`ms-vscode-remote.remote-containers`) is installed in your machine.

The dev container joins the application's `jasper_default` Docker network. If the network does not exist, the dev container's `initializeCommand` creates it on the host with the Docker Compose labels, so `./manage start` reuses it.

## Steps

1. Launch code in VSCode.
2. Hit `Ctrl + Shift + P`, select `Dev Containers: Open Folder in Container...` and wait for it to completely load.
3. Building the project.

```
./manage build
```

4. Starting the project.

```
./manage debug
```

## Notes

- The repository dev container uses Ubuntu 24.04 (`noble`) because the pinned Docker feature does not support Ubuntu 26.04 (`resolute`).
- DevContainer will fail to build/rebuild when connected to the BC Gov's VPN.

- You may find this command handy when wiping all unused containers, volumes, networks and images.
    ```
    docker system prune -a --volumes
    ```

## Using the Application

- By default, the main developer UI is exposed at; https://localhost:8080/
- The Swagger API and documentation is available at; https://localhost:8080/api/
- Which is also exposed directly at; http://localhost:5000/api/

# Running the Application on Docker

## Management Script

The `manage` script wraps the Docker process in easy to use commands.

To get full usage information on the script, run:

```
./manage -h
```

## MongoDB index management

- Declare indexes in `db/Contexts/JasperDbContext.cs`. API startup creates missing EF indexes on new and existing databases before seeding. It preserves unmanaged indexes and MongoDB's `_id` indexes.
- Before deploying a unique index, check existing documents against the intended constraint in every environment. Verify the startup account has permission to list and create indexes.
- Update, rename, or remove an index through an explicit, reviewed database operation. Removing its EF declaration leaves the database index in place. Dropping an index still declared in EF causes successful initialization to recreate it.
- Assess changes to uniqueness, key fields, order, collation, sparse options, partial filters, and TTL before deployment. Obtain data-retention approval for TTL indexes because they can delete documents.
- Startup verifies collection, name, ordered BSON keys and directions, and uniqueness for regular indexes. It flags unexpected sparse, partial, and TTL settings. Assess collation and advanced index options separately, along with vector indexes and indexes on owned entities mapped to their own collections.
- Investigate reconciliation errors. Seeding and startup may continue with constraints unenforced. Assess database load and startup time for large builds. Index work shares the five-minute deadline with migrations and seeding. During concurrent starts the catalog can show builds still in progress. Recheck after the builds finish. Failed reconciliation can leave some indexes created.
- Reverify indexes after restoring a database. Review index creation and verification behavior when upgrading the MongoDB EF provider.

## Building the Images

The first thing you'll need to do is build the Docker images.

To build the images, run:

```
./manage build
```

## Starting the Project

To start the project, run:

```
./manage start
```

This will start the project interactively; with all of the logs being written to the command line. Press `Ctrl-C` to shut down the services from the same shell window.

Any environment variables containing settings, configuration, or secrets can be placed in a `.env` file in the `docker` folder and they will automatically be picked up and loaded by the `./manage` script when you start the application.

## Stopping the Project

To stop the project, run:

```
./manage stop
```

This will shut down and clean up all of the containers in the project. This is a non-destructive process. The containers are not deleted so they will be reused the next time you run start.

Since the services are started interactively, you will have to issue this command from another shell window. This command can also be run after shutting down the services using the `Ctrl-C` method to clean up any services that may not have shutdown correctly.

## Using the Application

- By default, the main developer UI is exposed at; https://localhost:8080/jasper/
- The Swagger API and documentation is available at; https://localhost:8080/jasper/api/
- Which is also exposed directly at; http://localhost:5000/api/
